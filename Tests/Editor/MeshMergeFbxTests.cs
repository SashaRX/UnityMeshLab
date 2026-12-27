// MeshMergeFbxTests.cs — Merge Same-Material of FBX nodes, saved into the FBX document: the
// kept node takes the merged geometry, the merged-away nodes leave the file, the rest stays.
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

namespace SashaRX.MeshLab.Tests
{
    public class MeshMergeFbxTests
    {
        string folder;
        readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabMergeFbx_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) UnityEngine.Object.DestroyImmediate(o);
            created.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        // Three quad nodes: Crate at the origin, Bolt beside it, Other further away. With
        // instanced, Other shows Crate's mesh; with boltShares, Bolt does.
        static void WriteModel(string path, bool instanced, bool boltShares, bool uv0 = false, bool otherSharesBolt = false, bool materials = false, bool colors = false, bool triangleBolt = false)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Merge");
            FbxMesh Quad(string name, double size)
            {
                var data = triangleBolt && name == "Bolt" ? new FbxMeshData
                {
                    controlPoints = new double[] { 0, 0, 0, size, 0, 0, size, size, 0 },
                    polygonSizes = new[] { 3 }, polygonVertices = new[] { 0, 1, 2 },
                } : new FbxMeshData
                {
                    controlPoints = new double[] { 0, 0, 0, size, 0, 0, size, size, 0, 0, size, 0 },
                    polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 },
                };
                // A UV1 is written only after a UV0.
                if (uv0) { data.uvNames.Add("map1"); data.uvs.Add(new double[] { 0, 0, 1, 0, 1, 1, 0, 1 }); }
                if (materials) data.polygonMaterials = new[] { 0 };
                // A colour per corner, none alike: a quarter turn changes which point has which.
                if (colors) data.colors = new double[] { 1, 0, 0, 1, 0, 1, 0, 1, 0, 0, 1, 1, 1, 1, 1, 1 };
                return FbxStructureEdit.CreateMesh(scene, name, data);
            }
            var crate = Quad("Crate", 100);
            var sharedMaterial = FbxSurfacePhong.Create(scene, "Shared");
            var otherMaterial = FbxSurfacePhong.Create(scene, "OtherMat");
            void Node(string name, FbxMesh mesh, double x)
            {
                var node = FbxNode.Create(scene, name);
                node.LclTranslation.Set(new FbxDouble3(x, 0, 0));
                node.SetNodeAttribute(mesh);
                if (materials) node.AddMaterial(name == "Other" ? otherMaterial : sharedMaterial);
                scene.GetRootNode().AddChild(node);
            }
            var bolt = boltShares ? crate : Quad("Bolt", 30);
            Node("Crate", crate, 0);
            Node("Bolt", bolt, 200);
            Node("Other", instanced ? crate : otherSharesBolt ? bolt : Quad("Other", 50), 500);
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        // The model imported readable, placed in the scene as a prefab instance with a LODGroup,
        // Crate and Bolt sharing a material, Other another.
        (string path, UvToolContext ctx, GameObject instance) Scene(bool instanced, bool boltShares = false, bool unpack = false, bool lightmapUvs = false,
            bool otherSharesBolt = false, bool importMaterials = false, bool uv0 = false, bool colors = false, bool quadsAndTriangles = false)
        {
            string path = folder + "/model.fbx";
            WriteModel(Path.GetFullPath(path), instanced, boltShares, uv0: lightmapUvs || uv0, otherSharesBolt: otherSharesBolt, materials: importMaterials, colors: colors, triangleBolt: quadsAndTriangles);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.generateSecondaryUV = lightmapUvs;
            importer.keepQuads = quadsAndTriangles;
            importer.materialImportMode = importMaterials ? ModelImporterMaterialImportMode.ImportViaMaterialDescription : ModelImporterMaterialImportMode.None;
            importer.SaveAndReimport();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            created.Add(instance);
            // Unpacked, an object names its node by its own name only.
            if (unpack) PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            var shared = new Material(Shader.Find("Standard")) { name = "Shared" };
            var other = new Material(Shader.Find("Standard")) { name = "Other" };
            created.Add(shared); created.Add(other);
            var renderers = instance.GetComponentsInChildren<MeshRenderer>();
            // With the model's materials imported, the objects keep them.
            foreach (var r in importMaterials ? new MeshRenderer[0] : renderers)
            {
                r.sharedMaterial = r.name == "Other" ? other : shared;
                // An override of the instance: Undo goes back to it, not to the model's material.
                PrefabUtility.RecordPrefabInstancePropertyModifications(r);
            }
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, renderers.Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            return (path, ctx, instance);
        }

        static Vector3[] WorldPoints(Mesh mesh, Transform transform)
            => mesh.vertices.Select(transform.TransformPoint).Distinct(new Near()).OrderBy(v => v.x).ThenBy(v => v.y).ThenBy(v => v.z).ToArray();

        sealed class Near : IEqualityComparer<Vector3>
        {
            public bool Equals(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 1e-8f;
            public int GetHashCode(Vector3 v) => 0;
        }

        [Test]
        public void MergeIsWrittenIntoTheKeptNodeAndTheMergedNodesLeaveTheFile()
        {
            var (path, ctx, instance) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count);
            CollectionAssert.AreEquivalent(new[] { "Crate", "Bolt" }, report.merge[0].entries.Select(e => e.renderer.name));
            report.merge[0].entries.Sort((a, b) => a.renderer.name == "Crate" ? -1 : b.renderer.name == "Crate" ? 1 : 0);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            var kept = instance.GetComponentsInChildren<MeshFilter>().Single(f => f.sharedMesh != null && !EditorUtility.IsPersistent(f.sharedMesh));
            var merged = kept.sharedMesh;
            var expected = WorldPoints(merged, kept.transform);
            Assert.AreEqual(8, expected.Length, "both quads, in the kept object's space");
            var entry = ctx.MeshEntries.Single(e => e.meshFilter == kept);
            Assert.AreSame(merged, entry.sceneEditMesh, "the merge is the kept renderer's scene edit");
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(entry.fbxMesh), "of the mesh it imports");
            var record = MeshMergeRecords.Find(merged, path);
            Assert.IsNotNull(record);
            Assert.IsNull(record.refusal);
            Assert.AreEqual("Crate", record.kept.nodeName);
            CollectionAssert.AreEqual(new[] { "Bolt" }, record.absorbed.Select(p => p.nodeName));

            ctx.Assets.ExportFbxPublic(true);

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Bolt"), "the merged-away node left the file");
                var crate = FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single().GetMesh();
                Assert.AreEqual(2, crate.GetPolygonCount(), "the kept node holds both quads as quads, not Unity's four triangles");
                Assert.IsTrue(Enumerable.Range(0, 2).All(p => crate.GetPolygonSize(p) == 4));
                Assert.AreEqual(8, crate.GetControlPointsCount());
                var other = FbxStructureEdit.FindNodes(saved.Scene, "Other").Single().GetMesh();
                Assert.AreEqual(4, other.GetControlPointsCount(), "a node the merge did not take is left as it was");
                Assert.AreEqual(2, saved.Meshes.Count, "the removed node's mesh went with it");
            }
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            CollectionAssert.AreEquivalent(new[] { "Crate", "Other" }, model.GetComponentsInChildren<MeshRenderer>().Select(r => r.name));
            Assert.IsTrue(EditorUtility.IsPersistent(kept.sharedMesh), "the kept renderer shows the written mesh");
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(kept.sharedMesh));
            var actual = WorldPoints(kept.sharedMesh, kept.transform);
            Assert.AreEqual(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
                Assert.That(Vector3.Distance(expected[i], actual[i]), Is.LessThan(1e-4f), $"point {i}: {expected[i]} vs {actual[i]}");
        }

        [Test]
        public void AVariantOfTheModelLosesTheMergedNodesSlotsAndKeepsTheRest()
        {
            var (path, ctx, instance) = Scene(false);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            go.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.1f, go.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            string variant = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, variant);
            UnityEngine.Object.DestroyImmediate(go);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            ctx.Assets.ExportFbxPublic(true);

            var root = PrefabUtility.LoadPrefabContents(variant);
            try
            {
                var group = root.GetComponent<LODGroup>();
                var slots = group.GetLODs()[0].renderers;
                Assert.IsTrue(slots.All(r => r != null), "no empty slot where the merged-away node was");
                CollectionAssert.AreEquivalent(new[] { "Crate", "Other" }, slots.Select(r => r.name));
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        [Test]
        public void AVariantKeepsTheSlotOfANodeThatSharesTheMergedAwayMesh()
        {
            // Other shows Bolt's mesh: the mesh stays in the file for it, and so does its slot.
            var (path, ctx, instance) = Scene(false, otherSharesBolt: true);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            go.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.1f, go.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            string variant = folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, variant);
            UnityEngine.Object.DestroyImmediate(go);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            ctx.Assets.ExportFbxPublic(true);

            var root = PrefabUtility.LoadPrefabContents(variant);
            try
            {
                var slots = root.GetComponent<LODGroup>().GetLODs()[0].renderers;
                CollectionAssert.AreEquivalent(new[] { "Crate", "Other" }, slots.Where(r => r != null).Select(r => r.name));
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        [Test]
        public void AnUnpackedCopyLosesTheMergedAwayObjectButNotTheNodeSharingItsMesh()
        {
            var (path, ctx, _) = Scene(false, otherSharesBolt: true);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            go.transform.Find("Other").gameObject.AddComponent<MeshCollider>();
            string copy = folder + "/Copy.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, copy);
            UnityEngine.Object.DestroyImmediate(go);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            ctx.Assets.ExportFbxPublic(true);

            var root = PrefabUtility.LoadPrefabContents(copy);
            try
            {
                var shown = root.GetComponentsInChildren<MeshRenderer>(true).Select(r => r.name).ToList();
                CollectionAssert.DoesNotContain(shown, "Bolt", "the kept object shows Bolt's faces now: no second copy of them");
                CollectionAssert.Contains(shown, "Other", "Other's node keeps the shared mesh in the file");
                // The import names the shared mesh after Other now that Bolt's node is gone.
                var other = root.transform.Find("Other");
                Assert.IsNotNull(other.GetComponent<MeshFilter>().sharedMesh, "Other is given the shared mesh again under its new name");
                Assert.AreSame(other.GetComponent<MeshFilter>().sharedMesh, other.GetComponent<MeshCollider>().sharedMesh);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        [Test]
        public void AQuadNodeThatTakesATriangleInIsDrawnWholeByAnUnpackedCopy()
        {
            // Under Keep Quads the kept node's one submesh becomes two, both of its one material.
            var (path, ctx, instance) = Scene(false, importMaterials: true, quadsAndTriangles: true);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            string copy = folder + "/Copy.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, copy);
            UnityEngine.Object.DestroyImmediate(go);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            ctx.Assets.ExportFbxPublic(true);

            void DrawnWhole(GameObject root, string what)
            {
                var crate = root.GetComponentsInChildren<MeshRenderer>(true).Single(r => r.name.StartsWith("Crate", StringComparison.Ordinal));
                var mesh = crate.GetComponent<MeshFilter>().sharedMesh;
                CollectionAssert.AreEquivalent(new[] { MeshTopology.Quads, MeshTopology.Triangles }, Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTopology), what);
                CollectionAssert.AreEqual(new[] { "Shared", "Shared" }, crate.sharedMaterials.Select(m => m != null ? m.name : "none"), what + ": a material for each submesh, and none over");
            }
            DrawnWhole(AssetDatabase.LoadAssetAtPath<GameObject>(path), "the model");
            DrawnWhole(instance, "the merged object");
            var contents = PrefabUtility.LoadPrefabContents(copy);
            try { DrawnWhole(contents, "the unpacked copy"); }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }

        [Test]
        public void PointsMatchOnlyWithTheirUvsWhenUvsAreGiven()
        {
            var square = new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 };
            var uv = new double[] { 0, 0, 1, 0, 1, 1, 0, 1 };
            // The same square turned a quarter: the same points, each with its neighbour's UV.
            var turned = new double[] { 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0 };
            Assert.IsTrue(FbxStructureWrite.SamePoints(square, turned), "the point set alone cannot tell");
            Assert.IsTrue(FbxStructureWrite.SamePoints(square, square, uv, (double[])uv.Clone()));
            Assert.IsFalse(FbxStructureWrite.SamePoints(square, turned, uv, uv), "the texture turned with the square");
        }

        [Test]
        public void AMergeOfAnObjectTurnedInPlaceIsWrittenFromUnitysMesh([Values(false, true)] bool byColors)
        {
            // Told by its texture, or without one by its vertex colours.
            var (path, ctx, instance) = Scene(false, uv0: !byColors, colors: byColors);
            // Bolt turned a quarter about its own centre and face normal: its points stay where
            // the file's node puts them, its texture does not.
            var bolt = instance.GetComponentsInChildren<MeshFilter>().Single(f => f.name == "Bolt");
            var mesh = bolt.sharedMesh;
            var centre = bolt.transform.TransformPoint(mesh.bounds.center);
            var normal = bolt.transform.TransformDirection(mesh.normals[0]);
            Undo.RecordObject(bolt.transform, "turn");
            bolt.transform.RotateAround(centre, normal, 90);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            ctx.Assets.ExportFbxPublic(true);

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Bolt"), "the merge was saved");
            var crate = FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single().GetMesh();
            // Crate's own quad is kept; Bolt's turned faces come from Unity's mesh as two triangles
            // (the file's quad would put Bolt's texture back as it was).
            Assert.AreEqual(3, crate.GetPolygonCount(), "Crate's quad kept, Bolt's faces written from Unity's triangles");
        }

        [Test]
        public void AMergeOfColouredObjectsInPlaceIsAnExactCopy()
        {
            var (path, ctx, _) = Scene(false, colors: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));

            ctx.Assets.ExportFbxPublic(true);

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            var crate = FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single().GetMesh();
            Assert.AreEqual(2, crate.GetPolygonCount(), "the colours Unity imported match the file's within its 8 bits: both quads are copied");
        }

        [Test]
        public void TwoNodesOfOneMeshMergedIntoDifferentNodesEachGoToTheirOwn()
        {
            // A and C kept; B and D, one mesh between them, merged into A and C.
            string path = folder + "/shared.fbx";
            using (var manager = FbxManager.Create())
            {
                var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
                manager.SetIOSettings(io);
                var scene = FbxScene.Create(manager, "Shared");
                FbxMesh Quad(string name) => FbxStructureEdit.CreateMesh(scene, name, new FbxMeshData
                {
                    controlPoints = new double[] { 0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0 },
                    polygonSizes = new[] { 4 }, polygonVertices = new[] { 0, 1, 2, 3 },
                });
                var shared = Quad("BD");
                foreach (var (name, mesh, x) in new[] { ("A", Quad("A"), 0.0), ("B", shared, 20.0), ("C", Quad("C"), 100.0), ("D", shared, 120.0) })
                {
                    var node = FbxNode.Create(scene, name);
                    node.LclTranslation.Set(new FbxDouble3(x, 0, 0));
                    node.SetNodeAttribute(mesh);
                    scene.GetRootNode().AddChild(node);
                }
                using var exporter = FbxExporter.Create(manager, "Write");
                int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
                Assert.IsTrue(exporter.Initialize(Path.GetFullPath(path), format, io) && exporter.Export(scene));
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            string MeshOf(string node) => model.transform.Find(node).GetComponent<MeshFilter>().sharedMesh.name;
            MeshMergeRecords.Part Of(string node) => new MeshMergeRecords.Part { meshName = MeshOf(node), nodeName = node };
            Assert.AreEqual(MeshOf("B"), MeshOf("D"), "one mesh");
            foreach (var (name, keep) in new[] { ("AB", "A,B"), ("AD", "A,D") })
            {
                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                foreach (Transform child in go.transform.Cast<Transform>().ToList())
                    if (!keep.Split(',').Contains(child.name)) UnityEngine.Object.DestroyImmediate(child.gameObject);
                PrefabUtility.SaveAsPrefabAsset(go, folder + "/" + name + ".prefab");
                UnityEngine.Object.DestroyImmediate(go);
            }

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Of("B"), Of("A")), (Of("D"), Of("C")) });

            Assert.That(consumers.Refusals, Has.None.Contains("AB.prefab"), "B goes to A, which the prefab holds where the model has it");
            Assert.That(consumers.Refusals, Has.Some.Contains("'D' in '" + folder + "/AD.prefab'"), "D goes to C, which the prefab does not hold");
        }

        [Test]
        public void AnUnpackedCopyOfAMergeOfTwoNodesOfOneMeshIsNoRefusal()
        {
            // Bolt shows Crate's mesh and merges into Crate: both objects show that one mesh.
            var (path, _, _) = Scene(false, boltShares: true);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            string mesh = model.transform.Find("Crate").GetComponent<MeshFilter>().sharedMesh.name;
            var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/Copy.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[]
            {
                (new MeshMergeRecords.Part { meshName = mesh, nodeName = "Bolt" }, new MeshMergeRecords.Part { meshName = mesh, nodeName = "Crate" }),
            });

            Assert.That(consumers.Refusals, Has.None.Contains("Copy.prefab"), "the copy's Crate takes Bolt in where the model has it");
        }

        [Test]
        public void AnObjectAwayFromWhereTheKeptNodePutsItRefusesTheSave()
        {
            var (path, _, _) = Scene(false);
            foreach (var (name, offset) in new[] { ("InPlace", Vector3.zero), ("Moved", new Vector3(5, 0, 0)) })
            {
                var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                go.transform.Find("Crate").localPosition += offset;
                PrefabUtility.SaveAsPrefabAsset(go, folder + "/" + name + ".prefab");
                UnityEngine.Object.DestroyImmediate(go);
            }

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/Moved.prefab'"), "its faces would move with the kept object");
            Assert.That(consumers.Refusals, Has.None.Contains("InPlace.prefab"), "the kept object stands where the model puts it");
        }

        [Test]
        public void AColliderOfAMergedAwayMeshInASceneOpenedDuringTheSaveRefusesIt()
        {
            var (path, _, _) = Scene(false);
            var bolt = AssetDatabase.LoadAssetAtPath<GameObject>(path).transform.Find("Bolt").GetComponent<MeshFilter>().sharedMesh;
            var later = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Late").AddComponent<MeshCollider>().sharedMesh = bolt;
            Assert.IsTrue(EditorSceneManager.SaveScene(later, folder + "/Later.unity"));
            Assert.IsTrue(EditorSceneManager.SaveScene(EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single), folder + "/First.unity"));
            try
            {
                using var consumers = MeshStructureConsumers.Begin(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });
                UiJob.RunToEnd(consumers.Scanning());
                Assert.IsEmpty(consumers.Refusals);
                Assert.IsNull(ReadChanged(consumers));

                EditorSceneManager.OpenScene(folder + "/Later.unity", OpenSceneMode.Additive);

                StringAssert.Contains("'Late'", ReadChanged(consumers));
                Assert.IsNull(ReadChanged(consumers), "said once");
                Assert.AreEqual(1, consumers.Refusals.Count());
            }
            finally { EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); }
        }

        static string ReadChanged(MeshStructureConsumers consumers)
        {
            UiJob.RunToEnd(consumers.ReadingChanged());
            return consumers.RefusedNow;
        }

        [Test]
        public void AColliderOfAMergedAwayMeshInAPrefabSavedDuringTheSaveRefusesIt()
        {
            var (path, _, _) = Scene(false);
            var bolt = AssetDatabase.LoadAssetAtPath<GameObject>(path).transform.Find("Bolt").GetComponent<MeshFilter>().sharedMesh;
            var late = new GameObject("Late");
            try
            {
                string prefab = folder + "/Late.prefab";
                PrefabUtility.SaveAsPrefabAsset(late, prefab);
                using var consumers = MeshStructureConsumers.Begin(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });
                UiJob.RunToEnd(consumers.Scanning());
                Assert.IsNull(ReadChanged(consumers));

                late.AddComponent<MeshCollider>().sharedMesh = bolt;
                PrefabUtility.SaveAsPrefabAsset(late, prefab);
                StringAssert.Contains("'Late' in '" + prefab + "'", ReadChanged(consumers));
                Assert.IsNull(ReadChanged(consumers), "said once");

                AssetDatabase.DeleteAsset(prefab);
                Assert.IsNull(ReadChanged(consumers));
                Assert.That(consumers.Refusals, Has.None.Contains(prefab), "gone with its prefab");
            }
            finally { UnityEngine.Object.DestroyImmediate(late); }
        }

        [Test]
        public void AnObjectShowingAMergedAwayNodeWithoutTheKeptOneRefusesTheSave()
        {
            var (path, _, _) = Scene(false);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            UnityEngine.Object.DestroyImmediate(go.transform.Find("Crate").gameObject);
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/BoltOnly.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            // A second merge keeps Other, which the prefab shows: Bolt's own kept node is still missing.
            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")), (Node("Gone"), Node("Other")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/BoltOnly.prefab'"));
        }

        [Test]
        public void AKeptObjectWithoutItsRendererTakesNothingIn()
        {
            var (path, _, _) = Scene(false);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            UnityEngine.Object.DestroyImmediate(go.transform.Find("Crate").GetComponent<MeshRenderer>());
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/CrateUnrendered.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/CrateUnrendered.prefab'"), "nothing there would render Bolt's faces");
        }

        [Test]
        public void AKeptObjectOfAnotherMaterialTakesNothingIn()
        {
            var (path, _, _) = Scene(false);
            var red = new Material(Shader.Find("Standard")) { name = "Red" };
            var blue = new Material(Shader.Find("Standard")) { name = "Blue" };
            AssetDatabase.CreateAsset(red, folder + "/Red.mat");
            AssetDatabase.CreateAsset(blue, folder + "/Blue.mat");
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            go.transform.Find("Bolt").GetComponent<MeshRenderer>().sharedMaterial = red;
            go.transform.Find("Crate").GetComponent<MeshRenderer>().sharedMaterial = blue;
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/RedBolt.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/RedBolt.prefab'"), "its faces would turn blue");
        }

        [Test]
        public void AKeptObjectDrawnOtherwiseThanTheMergedAwayOneTakesNothingIn([Values("layer", "shadows", "lod", "siblingLod", "extraSlot")] string change)
        {
            var (path, _, _) = Scene(false);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            var bolt = go.transform.Find("Bolt");
            if (change == "layer") bolt.gameObject.layer = 2;
            else if (change == "shadows") bolt.GetComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // A second material on Crate's one submesh would draw Bolt's faces over again.
            else if (change == "extraSlot")
            {
                var crate = go.transform.Find("Crate").GetComponent<MeshRenderer>();
                crate.sharedMaterials = new[] { crate.sharedMaterial, crate.sharedMaterial };
            }
            // Bolt alone in LOD0, Crate in LOD1: the merged renderer cannot keep both ranges. The
            // group may sit on the root or on a sibling object beside the two.
            else
            {
                var holder = go;
                if (change == "siblingLod")
                {
                    holder = new GameObject("Lods");
                    holder.transform.SetParent(go.transform, false);
                }
                holder.AddComponent<LODGroup>().SetLODs(new[]
                {
                    new LOD(.5f, new Renderer[] { bolt.GetComponent<MeshRenderer>() }),
                    new LOD(.1f, new Renderer[] { go.transform.Find("Crate").GetComponent<MeshRenderer>() }),
                });
            }
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/Drawn.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/Drawn.prefab'"), "one renderer cannot keep both " + change);
        }

        [Test]
        public void AKeptObjectShownOtherwiseThanTheMergedAwayOneTakesNothingIn([Values("Crate", "Bolt", "BoltRenderer")] string hidden)
        {
            // Crate hidden: Bolt's faces would be hidden with it. Bolt switched off or without its
            // renderer: its faces would show.
            var (path, _, _) = Scene(false);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            if (hidden == "Crate") go.transform.Find("Crate").GetComponent<MeshRenderer>().enabled = false;
            else if (hidden == "Bolt") go.transform.Find("Bolt").gameObject.SetActive(false);
            else UnityEngine.Object.DestroyImmediate(go.transform.Find("Bolt").GetComponent<MeshRenderer>());
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/Hidden.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/Hidden.prefab'"));
        }

        [Test]
        public void AVariantThatMovesTheMergedAwayOrTheKeptNodeRefusesTheSave()
        {
            var (path, _, _) = Scene(false);
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            go.transform.Find("Bolt").localPosition += new Vector3(5, 0, 0);
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/MovedBolt.prefab");
            UnityEngine.Object.DestroyImmediate(go);
            go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            go.transform.Find("Crate").localPosition += new Vector3(5, 0, 0);
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/MovedCrate.prefab");
            UnityEngine.Object.DestroyImmediate(go);
            go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            go.transform.position = new Vector3(10, 0, 0);
            PrefabUtility.SaveAsPrefabAsset(go, folder + "/Placed.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/MovedBolt.prefab'"), "its faces would go back to the model's place");
            Assert.That(consumers.Refusals, Has.Some.Contains("'Bolt' in '" + folder + "/MovedCrate.prefab'"), "its faces would move with the kept node");
            Assert.That(consumers.Refusals, Has.None.Contains("Placed.prefab"), "the variant's own root placement is no change to the node");
        }

        [Test]
        public void ASkinnedRendererOfAMergedAwayMeshRefusesTheSave()
        {
            var (path, _, _) = Scene(false);
            var bolt = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Bolt");
            var go = new GameObject("SkinnedBolt");
            created.Add(go);
            go.AddComponent<SkinnedMeshRenderer>().sharedMesh = bolt;

            var consumers = MeshStructureConsumers.Scan(path, new List<MeshStructureConsumers.Split>(), new[] { (Node("Bolt"), Node("Crate")) });

            Assert.That(consumers.Refusals, Has.Some.Contains("'SkinnedBolt' has a SkinnedMeshRenderer using 'Bolt'"));
        }

        static MeshMergeRecords.Part Node(string name) => new MeshMergeRecords.Part { meshName = name, nodeName = name };

        static void KeepCrateFirst(MeshSplitMerge.Report report)
            => report.merge[0].entries.Sort((a, b) => IsCrate(a) ? -1 : IsCrate(b) ? 1 : 0);

        // Merge renames the object it keeps Crate_LOD0.
        static bool IsCrate(MeshEntry e) => e.renderer.name.StartsWith("Crate", StringComparison.Ordinal);

        [Test]
        public void AMergeOfAnEarlierMergeRemovesTheNodesOfBoth()
        {
            var (path, ctx, instance) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "first merge"));
            // Other takes the merged object's material, and is merged into it in turn.
            var other = instance.GetComponentsInChildren<MeshRenderer>().Single(r => r.name == "Other");
            other.sharedMaterial = instance.GetComponentsInChildren<MeshRenderer>().Single(r => r.name.StartsWith("Crate", StringComparison.Ordinal)).sharedMaterial;
            PrefabUtility.RecordPrefabInstancePropertyModifications(other);
            ctx.Refresh(ctx.LodGroup);
            report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "second merge"));
            var kept = instance.GetComponentsInChildren<MeshFilter>().Single();
            var record = MeshMergeRecords.Find(kept.sharedMesh, path);
            CollectionAssert.AreEquivalent(new[] { "Bolt", "Other" }, record.absorbed.Select(p => p.nodeName), "the earlier merge's nodes come along");

            ctx.Assets.ExportFbxPublic(true);
            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Bolt"));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Other"));
            Assert.AreEqual(12, FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single().GetMesh().GetControlPointsCount(), "three quads in one node");
        }

        [Test]
        public void AMergeOfAnEarlierMergeOfAnUnpackedModelKeepsTheNodeTheFirstOneKept()
        {
            // Unpacked, the merge renames Crate to Crate_LOD0: the second merge keeps the node the first recorded.
            var (path, ctx, instance) = Scene(false, unpack: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "first merge"));
            var other = instance.GetComponentsInChildren<MeshRenderer>().Single(r => r.name == "Other");
            other.sharedMaterial = instance.GetComponentsInChildren<MeshRenderer>().Single(r => r.name.StartsWith("Crate", StringComparison.Ordinal)).sharedMaterial;
            ctx.Refresh(ctx.LodGroup);
            report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "second merge"));
            var kept = instance.GetComponentsInChildren<MeshFilter>().Single();
            var record = MeshMergeRecords.Find(kept.sharedMesh, path);
            Assert.AreEqual("Crate", record.kept.nodeName, "the node the first merge kept, not the renamed object");
            CollectionAssert.AreEquivalent(new[] { "Bolt", "Other" }, record.absorbed.Select(p => p.nodeName));

            ctx.Assets.ExportFbxPublic(true);
            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Bolt"));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Other"));
            Assert.AreEqual(12, FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single().GetMesh().GetControlPointsCount(), "three quads in one node");
        }

        [Test]
        public void AMergeWithLightmapUvWorkSavesWithoutTheMeshItRemoved()
        {
            // Generate Lightmap UVs on, and the merge repacked: the save bakes UV1 for the whole model,
            // the merged-away Bolt among the meshes it does not load.
            var (path, ctx, _) = Scene(false, lightmapUvs: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var entry = ctx.MeshEntries.Single(IsCrate);
            var repacked = UnityEngine.Object.Instantiate(entry.sceneEditMesh);
            repacked.name = entry.sceneEditMesh.name;
            var bounds = repacked.bounds;
            repacked.SetUVs(1, repacked.vertices.Select(v => new Vector2(
                (v.x - bounds.min.x) / Mathf.Max(bounds.size.x, 1e-6f), (v.y - bounds.min.y) / Mathf.Max(bounds.size.y, 1e-6f))).ToList());
            created.Add(repacked);
            entry.repackedMesh = repacked;
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.IsEmpty(plan.refusals);
            Assert.IsTrue(plan.wholeMeshUv1Edited);
            string output = Path.Combine(Path.GetTempPath(), "merge_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                Assert.IsTrue(FbxChannelWrite.Write(path, group.Select(p => p.e.PreviewCopy(p.Item2)).ToList(), FbxChannelWrite.Supported, output, null, plan));
                using var written = FbxSourceDocument.Load(output);
                Assert.IsEmpty(FbxStructureEdit.FindNodes(written.Scene, "Bolt"));
                Assert.AreEqual(2, written.Meshes.Count);
            }
            finally { if (File.Exists(output)) File.Delete(output); }
        }

        [Test]
        public void AnExactMergeCopyKeepsTheLightmapUvTheSaveBakes()
        {
            // Generate Lightmap UVs on, the merge untouched, Other's UV1 repacked: the save bakes UV1
            // for the whole model, so Crate (the file has only its UV0) is written from Unity's mesh
            // with the generated UV1 rather than copied without it.
            var (path, ctx, _) = Scene(false, lightmapUvs: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var entry = ctx.MeshEntries.Single(e => e.renderer.name.StartsWith("Other", StringComparison.Ordinal));
            var repacked = UnityEngine.Object.Instantiate(entry.Baseline);
            repacked.name = entry.Baseline.name;
            repacked.SetUVs(1, repacked.vertices.Select(v => new Vector2(Mathf.Repeat(v.x * .01f, 1), Mathf.Repeat(v.y * .01f, 1))).ToList());
            created.Add(repacked);
            entry.repackedMesh = repacked;
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.IsEmpty(plan.refusals);
            string output = Path.Combine(Path.GetTempPath(), "merge_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                Assert.IsTrue(FbxChannelWrite.Write(path, group.Select(p => p.e.PreviewCopy(p.Item2)).ToList(), FbxChannelWrite.Supported, output, null, plan));
                using var written = FbxSourceDocument.Load(output);
                Assert.IsEmpty(FbxStructureEdit.FindNodes(written.Scene, "Bolt"));
                var crate = FbxStructureEdit.FindNodes(written.Scene, "Crate").Single().GetMesh();
                var sets = FbxLayerChannels.UvElements(crate);
                Assert.That(sets.Count, Is.GreaterThanOrEqualTo(2), "Crate keeps a lightmap UV");
                var uv1 = FbxLayerChannels.ReadUv(sets[1], new FbxLayerChannels.Topology(crate));
                Assert.That(uv1.Any(v => Math.Abs(v) > 1e-6), "Crate's lightmap UV is not collapsed to zero");
            }
            finally { if (File.Exists(output)) File.Delete(output); }
        }

        [Test]
        public void AnUnpackedObjectOfAMeshSeveralNodesShowIsRefused()
        {
            // Bolt and Other show one mesh: an unpacked object's name does not tell which node it is.
            var (path, ctx, _) = Scene(false, unpack: true, otherSharesBolt: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            var record = MeshSplitMerge.FileRecord(report.merge[0]);
            Assert.IsNotNull(record, "Crate's mesh is one node's");
            StringAssert.Contains("'Bolt'", record.refusal);
        }

        [Test]
        public void AnUnpackedKeptObjectOfAMeshSeveralNodesShowIsRefused()
        {
            // Crate and Bolt show one mesh, and Crate keeps the merge.
            var (path, ctx, _) = Scene(false, unpack: true, boltShares: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            var record = MeshSplitMerge.FileRecord(report.merge[0]);
            Assert.IsNotNull(record, "the merge is still the file's");
            StringAssert.Contains("'Crate' keeps the merge", record.refusal);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.That(plan.refusals, Has.Some.Contains("'Crate' keeps the merge"));
        }

        [Test]
        public void TwoCopiesOfOneNodeInAMergeAreRefused()
        {
            var (path, ctx, instance) = Scene(false);
            var bolt = instance.GetComponentsInChildren<MeshRenderer>().Single(r => r.name == "Bolt");
            var copy = UnityEngine.Object.Instantiate(bolt.gameObject, bolt.transform.parent);
            copy.name = "Bolt";
            var lods = instance.GetComponent<LODGroup>();
            lods.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            ctx.Refresh(lods);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(3, report.merge[0].entries.Count);
            KeepCrateFirst(report);
            var record = MeshSplitMerge.FileRecord(report.merge[0]);
            Assert.IsNotNull(record);
            StringAssert.Contains("a second time", record.refusal);
        }

        [Test]
        public void AMaterialReplacedOnAMergeOfASharedMeshGoesToTheKeptNode()
        {
            // Crate and Bolt show one mesh; both take another material, then are merged (Crate renamed Crate_LOD0).
            var (path, ctx, instance) = Scene(false, boltShares: true, importMaterials: true);
            var painted = new Material(Shader.Find("Standard")) { name = "Painted" };
            AssetDatabase.CreateAsset(painted, folder + "/Painted.mat");
            foreach (var r in instance.GetComponentsInChildren<MeshRenderer>().Where(r => r.name != "Other")) r.sharedMaterial = painted;
            ctx.Refresh(ctx.LodGroup);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.IsEmpty(plan.refusals);
            Assert.AreEqual(1, plan.merges.Count);
            var edit = plan.materials.Single();
            Assert.AreEqual("Crate", edit.nodeName, "the node the merge kept, not the renamed object");
            ctx.Assets.ExportFbxPublic(true);
            using var written = FbxSourceDocument.Load(Path.GetFullPath(path));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(written.Scene, "Bolt"));
            var crate = FbxStructureEdit.FindNodes(written.Scene, "Crate").Single();
            Assert.AreEqual(1, crate.GetMaterialCount());
            Assert.AreEqual("Painted", crate.GetMaterial(0).GetName());
        }

        [Test]
        public void MergesOfTwoInstancesThatShareANodeAreRefused()
        {
            // One instance merges Bolt into Crate; another, all three alike, merges Other into Bolt.
            var (path, ctx, instance) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "first merge"));

            var (ctx2, report2) = SecondInstance(path, instance);
            var entries = report2.merge[0].entries;
            entries.RemoveAll(e => e.renderer.name == "Crate");
            entries.Sort((a, b) => a.renderer.name == "Bolt" ? -1 : b.renderer.name == "Bolt" ? 1 : 0);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx2, report2.merge, "second merge"));

            var group = ctx.MeshEntries.Concat(ctx2.MeshEntries)
                .Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.AreEqual(2, plan.merges.Count);
            string output = Path.Combine(Path.GetTempPath(), "merge_" + Guid.NewGuid().ToString("N") + ".fbx");
            var error = Assert.Throws<FbxStructureRefusalException>(() => FbxChannelWrite.Write(path,
                group.Select(p => p.e.PreviewCopy(p.Item2)).ToList(), FbxChannelWrite.Supported, output, null, plan));
            StringAssert.Contains("'Bolt'", error.Message);
            Assert.IsFalse(File.Exists(output));
        }

        // Another instance of the model, its three objects of one material: one merge of all three.
        (UvToolContext ctx, MeshSplitMerge.Report report) SecondInstance(string path, GameObject first)
        {
            var second = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            created.Add(second);
            var renderers = second.GetComponentsInChildren<MeshRenderer>();
            var material = first.GetComponentsInChildren<MeshRenderer>().First().sharedMaterial;
            foreach (var r in renderers)
            {
                r.sharedMaterial = material;
                PrefabUtility.RecordPrefabInstancePropertyModifications(r);
            }
            var lods = second.AddComponent<LODGroup>();
            lods.SetLODs(new[] { new LOD(.1f, renderers.Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(lods);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count);
            return (ctx, report);
        }

        [Test]
        public void MergesOfTwoInstancesIntoOneNodeThatTookInDifferentNodesAreRefused()
        {
            // One instance merges Bolt into Crate, another Other into Crate: the file has one Crate mesh.
            var (path, ctx, instance) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "first merge"));

            var (ctx2, report2) = SecondInstance(path, instance);
            report2.merge[0].entries.RemoveAll(e => e.renderer.name == "Bolt");
            KeepCrateFirst(report2);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx2, report2.merge, "second merge"));

            var group = ctx.MeshEntries.Concat(ctx2.MeshEntries)
                .Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.IsTrue(plan.refusals.Exists(r => r.Contains("merged different nodes into it")), string.Join("; ", plan.refusals));
            Assert.AreEqual(1, plan.merges.Count);
        }

        [Test]
        public void ARefusalEmptiedByADomainReloadIsNoRefusal()
        {
            // A domain reload brings a record's null refusal back as an empty string.
            var record = new MeshMergeRecords.Record { refusal = "" };
            Assert.IsFalse(record.Refused);
            record.Refuse("the reason");
            Assert.AreEqual("the reason", record.refusal);
            record.Refuse("another");
            Assert.AreEqual("the reason", record.refusal);
            record.Refuse(null);
            Assert.IsTrue(record.Refused);
        }

        [Test]
        public void AnInstanceOfAnotherModelShowingThisFilesMeshIsNoNodeOfIt()
        {
            var (path, _, instance) = Scene(false);
            string otherPath = folder + "/other.fbx";
            WriteModel(Path.GetFullPath(otherPath), false, false);
            AssetDatabase.ImportAsset(otherPath, ImportAssetOptions.ForceSynchronousImport);
            var other = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(otherPath));
            created.Add(other);
            var foreign = other.GetComponentsInChildren<MeshFilter>().Single(f => f.name == "Bolt");
            var own = instance.GetComponentsInChildren<MeshFilter>().Single(f => f.name == "Bolt");
            foreign.sharedMesh = own.sharedMesh;
            Assert.IsNull(MeshMergeRecords.PartOf(new MeshEntry { renderer = foreign.GetComponent<MeshRenderer>(), meshFilter = foreign, fbxMesh = own.sharedMesh }, path),
                "its node is of the other file");
            var part = MeshMergeRecords.PartOf(new MeshEntry { renderer = own.GetComponent<MeshRenderer>(), meshFilter = own, fbxMesh = own.sharedMesh }, path);
            Assert.AreEqual("Bolt", part.nodeName);
        }

        [Test]
        public void AMergeOfANodeThatAGeneratedLodReplacesIsRefused()
        {
            var (path, ctx, _) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            // A LOD of Crate generated under the merged-away node's name.
            var lod = UnityEngine.Object.Instantiate(group[0].Item2);
            created.Add(lod);
            plan.lods.Add(new FbxStructurePlan.NewLod { name = "Bolt", sourceName = "Crate", mesh = lod });
            string output = Path.Combine(Path.GetTempPath(), "merge_" + Guid.NewGuid().ToString("N") + ".fbx");
            var error = Assert.Throws<FbxStructureRefusalException>(() => FbxChannelWrite.Write(path,
                group.Select(p => p.e.PreviewCopy(p.Item2)).ToList(), FbxChannelWrite.Supported, output, null, plan));
            StringAssert.Contains("'Bolt'", error.Message);
            StringAssert.Contains("LOD", error.Message);
            Assert.IsFalse(File.Exists(output));
        }

        [Test]
        public void ACleanupEditOfTheMergesWorkingCopyCarriesTheMerge()
        {
            var (path, ctx, instance) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var entry = ctx.MeshEntries.Single(IsCrate);
            var merged = entry.sceneEditMesh;
            // A pipeline working copy of the merge, then a Cleanup edit of it.
            var working = UnityEngine.Object.Instantiate(merged);
            working.name = merged.name;
            created.Add(working);
            entry.originalMesh = working;
            entry.meshFilter.sharedMesh = working;
            Assert.IsTrue(MeshHygieneUtility.PrepareWritable(entry, "test edit", out var edit));
            Assert.AreNotSame(merged, edit);
            Assert.AreSame(edit, entry.sceneEditMesh);
            var record = MeshMergeRecords.Find(edit, path);
            Assert.IsNotNull(record, "the edit is still the merge");
            CollectionAssert.AreEqual(new[] { "Bolt" }, record.absorbed.Select(p => p.nodeName));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.AreEqual(1, plan.merges.Count);
            Assert.IsTrue(plan.merges[0].exact, "a copy with nothing changed is still the merge as made: the file's polygons are copied");
        }

        [Test]
        public void AMergeChangedAfterwardsIsWrittenWithItsChange()
        {
            var (path, ctx, instance) = Scene(false);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var entry = ctx.MeshEntries.Single(IsCrate);
            var merged = entry.sceneEditMesh;
            var record = MeshMergeRecords.Find(merged, path);
            Assert.IsTrue(record.Untouched(merged), "as made");
            // An edit in place: the Bolt's faces removed, its points left in the mesh.
            var triangles = merged.triangles;
            var crateTriangles = triangles.Take(6).ToArray();
            merged.SetTriangles(crateTriangles, 0);
            Assert.IsFalse(record.Untouched(merged));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using (var plan = FbxStructureWrite.Plan(path, group, 0))
                Assert.IsFalse(plan.merges.Single().exact, "the file's polygons would bring the removed faces back");

            ctx.Assets.ExportFbxPublic(true);

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Bolt"), "the merged-away node left the file");
            var crate = FbxStructureEdit.FindNodes(saved.Scene, "Crate").Single().GetMesh();
            int fileTriangles = Enumerable.Range(0, crate.GetPolygonCount()).Sum(p => crate.GetPolygonSize(p) - 2);
            Assert.AreEqual(2, fileTriangles, "only the faces the edit left");
        }

        [Test]
        public void SavingAgainAfterAnUndoOfTheSaveSkipsANodeAlreadyGoneWhoseMeshLivesOn()
        {
            var (path, ctx, instance) = Scene(false, boltShares: true);
            var report = MeshSplitMerge.Scan(ctx);
            KeepCrateFirst(report);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var kept = instance.GetComponentsInChildren<MeshFilter>().Single(f => f.name.StartsWith("Crate", StringComparison.Ordinal));
            var merged = kept.sharedMesh;
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            int saveGroup = Undo.GetCurrentGroup();
            ctx.Assets.ExportFbxPublic(true);
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(saveGroup);
            Assert.IsTrue(EditorUtility.IsPersistent(kept.sharedMesh));
            Undo.PerformUndo();
            Assert.AreEqual(merged.GetInstanceID(), kept.sharedMesh.GetInstanceID(), "the Undo of the save brings the merge back as a scene edit");
            ctx.Refresh(ctx.LodGroup);
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.IsEmpty(plan.refusals);
            string output = Path.Combine(Path.GetTempPath(), "merge_" + Guid.NewGuid().ToString("N") + ".fbx");
            try
            {
                Assert.IsTrue(FbxChannelWrite.Write(path, group.Select(p => p.e.PreviewCopy(p.Item2)).ToList(), FbxChannelWrite.Supported, output, null, plan));
                using var written = FbxSourceDocument.Load(output);
                Assert.IsEmpty(FbxStructureEdit.FindNodes(written.Scene, "Bolt"));
                Assert.AreEqual(1, FbxStructureEdit.FindNodes(written.Scene, "Crate").Count);
            }
            finally { if (File.Exists(output)) File.Delete(output); }
        }

        [Test]
        public void AMergeOfAnInstancedMeshShownByAnotherNodeIsRefused()
        {
            var (path, ctx, _) = Scene(true);
            var report = MeshSplitMerge.Scan(ctx);
            report.merge[0].entries.Sort((a, b) => a.renderer.name == "Crate" ? -1 : b.renderer.name == "Crate" ? 1 : 0);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.AreEqual(1, plan.merges.Count);
            string output = Path.Combine(Path.GetTempPath(), "merge_" + Guid.NewGuid().ToString("N") + ".fbx");
            var before = File.ReadAllBytes(path);
            var error = Assert.Throws<FbxStructureRefusalException>(() => FbxChannelWrite.Write(path,
                group.Select(p => p.e.PreviewCopy(p.Item2)).ToList(), FbxChannelWrite.Supported, output, null, plan));
            StringAssert.Contains("'Other'", error.Message);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.IsFalse(File.Exists(output));
        }

        [Test]
        public void AMergeWithAnObjectFromNoFileIsRefusedWithTheReason()
        {
            var (path, ctx, instance) = Scene(false);
            // Bolt shows a mesh of its own now, made in the scene: no node of the file.
            var bolt = instance.GetComponentsInChildren<MeshFilter>().Single(f => f.name == "Bolt");
            var loose = UnityEngine.Object.Instantiate(bolt.sharedMesh);
            created.Add(loose);
            bolt.sharedMesh = loose;
            ctx.Refresh(ctx.LodGroup);
            var report = MeshSplitMerge.Scan(ctx);
            report.merge[0].entries.Sort((a, b) => a.renderer.name == "Crate" ? -1 : b.renderer.name == "Crate" ? 1 : 0);
            var record = MeshSplitMerge.FileRecord(report.merge[0]);
            Assert.IsNotNull(record);
            StringAssert.Contains("'Bolt'", record.refusal);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "test merge"));
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.That(plan.refusals, Has.Some.Contains("'Bolt'"));
        }

        [Test]
        public void ReplaceMaterialSwapsEverySlotOfThatMaterialWithUndo()
        {
            var (_, ctx, instance) = Scene(false);
            var shared = instance.GetComponentsInChildren<MeshRenderer>().First(r => r.name == "Crate").sharedMaterial;
            var replacement = new Material(Shader.Find("Standard")) { name = "Replacement" };
            created.Add(replacement);
            CollectionAssert.AreEquivalent(new[] { "Shared", "Other" }, CleanupTool.ModelMaterials(ctx.MeshEntries).Select(m => m.name));
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(2, CleanupTool.ReplaceMaterial(ctx.MeshEntries, shared, replacement, "test replace"));
            var names = instance.GetComponentsInChildren<MeshRenderer>().ToDictionary(r => r.name, r => r.sharedMaterial.name);
            Assert.AreEqual("Replacement", names["Crate"]);
            Assert.AreEqual("Replacement", names["Bolt"]);
            Assert.AreEqual("Other", names["Other"]);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreSame(shared, instance.GetComponentsInChildren<MeshRenderer>().First(r => r.name == "Bolt").sharedMaterial);
        }
    }
}
#endif
