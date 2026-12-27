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

namespace SashaRX.MeshLab.Tests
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

        // Crate: a quad of material Wood and a pentagon of Metal beside it, with a UV set named
        // "map1" whose values are the points' (x / 250, y / 100). Other: a quad of its own further
        // away, so the model has a root with two children.
        static void WriteModel(string path) => WriteModel(path, CrateCorners, new[] { 4, 5 }, new[] { 0, 1 });

        internal static void WriteModel(string path, int[] corners, int[] sizes, int[] materials)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Split");
            var crateData = new FbxMeshData
            {
                controlPoints = CratePoints,
                polygonSizes = sizes, polygonVertices = corners,
                polygonMaterials = materials,
                normals = Enumerable.Repeat(new double[] { 0, 0, 1 }, corners.Length).SelectMany(n => n).ToArray(),
            };
            crateData.uvNames.Add("map1");
            crateData.uvs.Add(corners.SelectMany(c => new[] { CratePoints[c * 3] / 250, CratePoints[c * 3 + 1] / 100 }).ToArray());
            var crateMesh = FbxStructureEdit.CreateMesh(scene, "Crate", crateData);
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

        static readonly double[] CratePoints = { 0, 0, 0, 100, 0, 0, 100, 100, 0, 0, 100, 0, 200, 0, 0, 200, 100, 0, 250, 50, 0 };
        static readonly int[] CrateCorners = { 0, 1, 2, 3, 1, 4, 6, 5, 2 };

        // The part's polygons in the file: their sizes, their points among the source's, each
        // corner's UV the value of its point as the source had it; a quad's corners in the source's order.
        static void AssertCopied(FbxMesh mesh, int[] sourceCorners, int[] sizes, string name)
        {
            CollectionAssert.AreEqual(sizes, Enumerable.Range(0, mesh.GetPolygonCount()).Select(mesh.GetPolygonSize).ToArray(),
                $"{name}: a quad stays a quad, a pentagon becomes Unity's three triangles");
            Assert.AreEqual(sourceCorners.Length, mesh.GetControlPointsCount(), name);
            var uv = FbxLayerChannels.UvElements(mesh).Single();
            var values = FbxLayerChannels.ReadUv(uv, new FbxLayerChannels.Topology(mesh));
            var points = sourceCorners.Select(c => (CratePoints[c * 3], CratePoints[c * 3 + 1])).ToList();
            for (int p = 0, corner = 0; p < mesh.GetPolygonCount(); p++)
                for (int k = 0; k < mesh.GetPolygonSize(p); k++, corner++)
                {
                    var point = mesh.GetControlPointAt(mesh.GetPolygonVertex(p, k));
                    Assert.That(points, Has.Member((point.X, point.Y)), $"{name} polygon {p} corner {k}");
                    if (sizes.Length == 1)
                        Assert.AreEqual(points[k], (point.X, point.Y), $"{name} corner {k} keeps its place in the winding");
                    Assert.AreEqual(point.X / 250, values[corner * 2], $"{name} corner {corner} u");
                    Assert.AreEqual(point.Y / 100, values[corner * 2 + 1], $"{name} corner {corner} v");
                }
        }

        // The crate as a quad and a triangle of Wood and a quad of Metal, imported with Keep Quads: three submeshes, two
        // of them on the file's one Wood slot.
        (string path, GameObject instance) MixedModel()
        {
            var (path, instance) = Model(new[] { 0, 1, 2, 3, 4, 6, 5, 1, 4, 5, 2 }, new[] { 4, 3, 4 }, new[] { 0, 0, 1 }, keepQuads: true);
            CollectionAssert.AreEquivalent(new[] { (MeshTopology.Quads, "Wood"), (MeshTopology.Triangles, "Wood"), (MeshTopology.Quads, "Metal") },
                Slots(Renderer(instance, "Crate")), "the fixture's submeshes");
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            return (path, instance);
        }

        // Each submesh's topology with the material drawn on it.
        static List<(MeshTopology topology, string material)> Slots(MeshRenderer renderer)
        {
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            var materials = renderer.sharedMaterials;
            Assert.AreEqual(mesh.subMeshCount, materials.Length, $"{renderer.name}: a material for each submesh, and none over");
            return materials.Select((m, s) => (mesh.GetTopology(s), m != null ? m.name : "none")).ToList();
        }

        (string path, GameObject instance) Model() => Model(CrateCorners, new[] { 4, 5 }, new[] { 0, 1 }, keepQuads: false);

        (string path, GameObject instance) Model(int[] corners, int[] sizes, int[] materials, bool keepQuads)
        {
            string path = folder + "/model.fbx";
            WriteModel(Path.GetFullPath(path), corners, sizes, materials);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.keepQuads = keepQuads;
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
        public void SplitInALodGroupWritesThePartsBesideTheNodeAndTheSceneTakesThem([Values(false, true)] bool inSteps)
        {
            var (path, instance) = Model();
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var crate = Renderer(instance, "Crate");
            crate.receiveShadows = false;
            PrefabUtility.RecordPrefabInstancePropertyModifications(crate);
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);
            var record = MeshSplitRecords.Find(Renderer(instance, "Crate_Wood").GetComponent<MeshFilter>().sharedMesh, path);
            Assert.IsNotNull(record, "the part knows the node it came from");
            Assert.IsFalse(record.Refused, record.refusal);
            Assert.AreEqual("Crate", record.source.nodeName);
            Assert.IsFalse(record.underSource, "in a LODGroup the parts go beside the node");
            var metalPart = Renderer(instance, "Crate_Metal").gameObject;
            metalPart.AddComponent<MeshCollider>();
            var marker = new GameObject("Marker");
            marker.transform.SetParent(metalPart.transform, false);
            // It points at its own part and at the other one.
            marker.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new Renderer[] { metalPart.GetComponent<MeshRenderer>(), Renderer(instance, "Crate_Wood") }) });
            Renderer(instance, "Crate_Wood").enabled = false;
            metalPart.transform.localPosition += new Vector3(0, 2, 0);
            metalPart.layer = 2;
            metalPart.GetComponent<MeshRenderer>().probeAnchor = metalPart.transform;
            // An object outside the model's instance points at the part too.
            var outside = new GameObject("Outside");
            created.Add(outside);
            outside.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new Renderer[] { metalPart.GetComponent<MeshRenderer>() }) });
            GameObjectUtility.SetStaticEditorFlags(metalPart, StaticEditorFlags.BatchingStatic);
            var placed = metalPart.transform.position;

            // In a job's steps the scenes are asked for what refers to the parts before the parts go.
            if (inSteps) UiJob.RunToEnd(ctx.Assets.SaveModelSteps(true, _ => { }));
            else ctx.Assets.ExportFbxPublic(true);

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                Assert.IsEmpty(FbxStructureEdit.FindNodes(saved.Scene, "Crate"), "the split node left the file");
                foreach (var (name, material, corners, sizes) in new[]
                {
                    ("Crate_Wood", "Wood", new[] { 0, 1, 2, 3 }, new[] { 4 }),
                    ("Crate_Metal", "Metal", new[] { 1, 4, 6, 5, 2 }, new[] { 3, 3, 3 }),
                })
                {
                    var node = FbxStructureEdit.FindNodes(saved.Scene, name).Single();
                    Assert.AreEqual(1, node.GetMaterialCount(), name);
                    Assert.AreEqual(material, node.GetMaterial(0).GetName(), name);
                    AssertCopied(node.GetMesh(), corners, sizes, name);
                }
                Assert.AreEqual(new List<string> { "map1" }, saved.UvSetNames("Crate_Metal"), "the UV set keeps its name");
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
            foreach (var r in slots.Where(r => r.name.StartsWith("Crate_", StringComparison.Ordinal)))
                Assert.IsFalse(r.receiveShadows, $"{r.name} keeps the renderer settings the split gave its part");
            var metal = slots.Single(r => r.name == "Crate_Metal");
            Assert.IsTrue(metal.TryGetComponent<MeshCollider>(out var added), "the collider added to the part moved onto the node");
            Assert.AreSame(metal.GetComponent<MeshFilter>().sharedMesh, added.sharedMesh, "with the node's mesh");
            var moved = metal.transform.Find("Marker");
            Assert.IsNotNull(moved, "so did the part's child object");
            CollectionAssert.AreEqual(new Renderer[] { metal, slots.Single(r => r.name == "Crate_Wood") }, moved.GetComponent<LODGroup>().GetLODs()[0].renderers,
                "its references to the parts' renderers, its own and the other's, are the nodes' now");
            Assert.IsFalse(slots.Single(r => r.name == "Crate_Wood").enabled, "a part hidden before the save leaves its node hidden");
            Assert.That(Vector3.Distance(placed, metal.transform.position), Is.LessThan(1e-4f), "a part moved before the save leaves its node where it was put");
            Assert.AreEqual(2, metal.gameObject.layer, "the part's layer goes to the node, its collider with it");
            Assert.AreEqual(StaticEditorFlags.BatchingStatic, GameObjectUtility.GetStaticEditorFlags(metal.gameObject), "so do its static flags");
            Assert.AreSame(metal.transform, metal.probeAnchor, "a part anchored to itself leaves its node anchored to itself");
            Assert.AreSame(metal, outside.GetComponent<LODGroup>().GetLODs()[0].renderers.Single(), "an object outside the instance points at the node now");
            Assert.AreEqual(1, instance.GetComponentsInChildren<Transform>(true).Count(t => t.name == "Crate_Metal"), "the hierarchy holds the node once, the part gone");
        }

        [Test]
        public void SplitOfAMeshShownAloneKeepsTheNodeAsTheContainerOfItsParts()
        {
            var (path, instance) = Model();
            var crate = Renderer(instance, "Crate");
            var crateObject = crate.gameObject;
            var ctx = new UvToolContext();
            ctx.RefreshStandalone(crate);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);
            Assert.AreSame(crateObject, ctx.StandaloneRoot, "the crate's object holds its parts");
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

        // A prefab asset of the model with a LODGroup over its renderers: an instance of it (a
        // variant, as LOD Setup makes), or an unpacked copy.
        string PrefabOf(string path, bool unpack, string name)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            if (unpack) PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            var group = go.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, go.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            string prefab = folder + "/" + name + ".prefab";
            PrefabUtility.SaveAsPrefabAsset(go, prefab);
            UnityEngine.Object.DestroyImmediate(go);
            return prefab;
        }

        static void InPrefab(string prefab, Action<GameObject> check)
        {
            var root = PrefabUtility.LoadPrefabContents(prefab);
            try { check(root); }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        [Test]
        public void PrefabsOfTheModelStayBoundToThePartsAfterTheSave()
        {
            var (path, instance) = Model();
            string variant = PrefabOf(path, false, "Variant");
            string copy = PrefabOf(path, true, "Copy");
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);
            group.localReferencePoint = Vector3.zero;
            group.size = 0.001f;

            ctx.Assets.ExportFbxPublic(true);

            var parts = new[] { "Crate_Wood", "Crate_Metal" };
            InPrefab(variant, root =>
            {
                var slots = root.GetComponent<LODGroup>().GetLODs()[0].renderers;
                Assert.IsTrue(slots.All(r => r != null), "no empty slot where the split node was");
                CollectionAssert.AreEquivalent(parts.Append("Other"), slots.Select(r => r.name), "the variant's LODGroup holds the model's new nodes");
            });
            InPrefab(copy, root =>
            {
                var crate = root.transform.Find("Crate");
                Assert.IsNotNull(crate, "the copy's object stays as the container of the parts");
                Assert.IsNull(crate.GetComponent<MeshRenderer>());
                Assert.IsNull(crate.GetComponent<MeshFilter>());
                foreach (var (name, material) in new[] { ("Crate_Wood", "Wood"), ("Crate_Metal", "Metal") })
                {
                    var part = crate.Find(name);
                    Assert.IsNotNull(part, name);
                    var mesh = part.GetComponent<MeshFilter>().sharedMesh;
                    Assert.IsNotNull(mesh, $"{name} shows the file's mesh");
                    Assert.AreEqual(path, AssetDatabase.GetAssetPath(mesh), name);
                    Assert.AreEqual(name, mesh.name);
                    Assert.AreEqual(material, part.GetComponent<MeshRenderer>().sharedMaterial.name, $"{name} keeps the material it showed on its submesh");
                }
                var slots = root.GetComponent<LODGroup>().GetLODs()[0].renderers;
                Assert.IsTrue(slots.All(r => r != null));
                CollectionAssert.AreEquivalent(parts.Append("Other"), slots.Select(r => r.name), "the copy's LODGroup holds the parts where the crate was");
            });
            Assert.That(group.GetLODs()[0].renderers.All(r => r != null));
            Assert.That(group.size, Is.GreaterThan(0.01f), "the scene's LODGroup bounds were calculated again");
            Assert.That(group.localReferencePoint.x, Is.Not.EqualTo(0f), "its centre moved to the meshes'");
        }

        [Test]
        public void MeshCollidersOfTheSplitNodesMeshMoveOntoTheParts()
        {
            var (path, instance) = Model();
            // A variant whose model object has a collider added, and an object that only collides.
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            var crateMesh = Renderer(go, "Crate").GetComponent<MeshFilter>().sharedMesh;
            Renderer(go, "Crate").gameObject.AddComponent<MeshCollider>().sharedMesh = crateMesh;
            string variant = folder + "/ColliderVariant.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, variant);
            UnityEngine.Object.DestroyImmediate(go);
            var only = new GameObject("CollisionOnly") { tag = "Respawn" };
            var collider = only.AddComponent<MeshCollider>();
            collider.sharedMesh = crateMesh;
            collider.isTrigger = false;
            collider.convex = true;
#if UNITY_2022_2_OR_NEWER
            collider.excludeLayers = 1 << 3;
#endif
            string copy = folder + "/CollisionOnly.prefab";
            PrefabUtility.SaveAsPrefabAsset(only, copy);
            UnityEngine.Object.DestroyImmediate(only);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            var parts = new[] { "Crate_Wood", "Crate_Metal" };
            InPrefab(variant, root =>
            {
                foreach (var name in parts)
                {
                    var part = root.GetComponentsInChildren<Transform>(true).Single(t => t.name == name);
                    var moved = part.GetComponent<MeshCollider>();
                    Assert.IsNotNull(moved, $"{name}, the model's new node, takes the collider the split node had");
                    Assert.AreEqual(name, moved.sharedMesh.name);
                    Assert.AreEqual(path, AssetDatabase.GetAssetPath(moved.sharedMesh));
                }
            });
            InPrefab(copy, root =>
            {
                Assert.IsNull(root.GetComponent<MeshCollider>(), "the emptied collider went");
                foreach (var name in parts)
                {
                    var part = root.transform.Find(name);
                    Assert.IsNotNull(part, $"{name} holds its share of the collision");
                    Assert.IsNull(part.GetComponent<MeshRenderer>(), "a collider-only object stays collider-only");
                    var moved = part.GetComponent<MeshCollider>();
                    Assert.AreEqual(name, moved.sharedMesh.name);
                    Assert.IsTrue(moved.convex, "with the collider's settings");
                    Assert.AreEqual("Respawn", part.tag, "and the object's tag, which collision handlers read");
#if UNITY_2022_2_OR_NEWER
                    Assert.AreEqual(1 << 3, moved.excludeLayers.value, "its layer filtering included");
#endif
                }
            });
        }

        [Test]
        public void AMaterialGivenTheRendererBeforeTheSplitIsSavedOnItsPart()
        {
            var (path, instance) = Model();
            var crate = Renderer(instance, "Crate");
            var steel = new Material(Shader.Find("Standard")) { name = "Steel" };
            created.Add(steel);
            var materials = crate.sharedMaterials;
            int metal = Array.FindIndex(materials, m => m != null && m.name == "Metal");
            Assert.That(metal, Is.GreaterThanOrEqualTo(0), "the fixture's crate shows Metal");
            materials[metal] = steel;
            crate.sharedMaterials = materials;
            PrefabUtility.RecordPrefabInstancePropertyModifications(crate);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            using var saved = FbxSourceDocument.Load(Path.GetFullPath(path));
            // A part is named for the material it shows.
            var node = FbxStructureEdit.FindNodes(saved.Scene, "Crate_Steel").Single();
            Assert.AreEqual("Steel", node.GetMaterial(0).GetName(), "the override made before the split goes to the part's node");
            Assert.AreEqual("Wood", FbxStructureEdit.FindNodes(saved.Scene, "Crate_Wood").Single().GetMaterial(0).GetName(), "a submesh left as the model has it keeps its material");
        }

        [Test]
        public void AnotherInstancesMaterialForTheSplitNodeGoesToItsPart()
        {
            var (path, instance) = Model();
            string variant = PrefabOf(path, false, "Variant");
            var contents = PrefabUtility.LoadPrefabContents(variant);
            var steel = new Material(Shader.Find("Standard")) { name = "Steel" };
            AssetDatabase.CreateAsset(steel, folder + "/Steel.mat");
            var crate = Renderer(contents, "Crate");
            var materials = crate.sharedMaterials;
            int metal = Array.FindIndex(materials, m => m != null && m.name == "Metal");
            materials[metal] = steel;
            crate.sharedMaterials = materials;
            crate.receiveShadows = false;
            crate.scaleInLightmap = 0.5f;
            PrefabUtility.SaveAsPrefabAsset(contents, variant);
            PrefabUtility.UnloadPrefabContents(contents);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            InPrefab(variant, root =>
            {
                var part = Renderer(root, "Crate_Metal");
                Assert.AreEqual("Steel", part.sharedMaterial.name, "the variant's material for the metal submesh goes to that part");
                Assert.IsFalse(part.receiveShadows, "with its renderer settings");
                Assert.AreEqual(0.5f, part.scaleInLightmap, "MeshRenderer ones too, read before the variant's contents were unloaded");
                var wood = Renderer(root, "Crate_Wood");
                Assert.AreEqual("Wood", wood.sharedMaterial.name);
                var source = PrefabUtility.GetCorrespondingObjectFromSource(wood);
                Assert.IsFalse(PrefabUtility.GetPropertyModifications(root).Any(m => m.target == source && m.propertyPath.StartsWith("m_Materials", StringComparison.Ordinal)),
                    "a slot the variant inherited stays inherited: a material the save changes in the file reaches it");
            });
        }

        [Test]
        public void APartOfQuadsAndTrianglesIsDrawnWholeByEveryObjectOfTheModel()
        {
            var (path, instance) = MixedModel();
            var steel = new Material(Shader.Find("Standard")) { name = "Steel" };
            AssetDatabase.CreateAsset(steel, folder + "/Steel.mat");
            string variant = PrefabOf(path, false, "Variant"), copy = PrefabOf(path, true, "Copy");
            // Both show Steel on the triangle of Wood alone.
            foreach (string prefab in new[] { variant, copy })
            {
                var contents = PrefabUtility.LoadPrefabContents(prefab);
                var crate = Renderer(contents, "Crate");
                var own = crate.sharedMaterials;
                own[Slots(crate).IndexOf((MeshTopology.Triangles, "Wood"))] = steel;
                crate.sharedMaterials = own;
                PrefabUtility.SaveAsPrefabAsset(contents, prefab);
                PrefabUtility.UnloadPrefabContents(contents);
            }
            var ctx = new UvToolContext();
            ctx.Refresh(instance.GetComponent<LODGroup>());
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
            {
                var node = FbxStructureEdit.FindNodes(saved.Scene, "Crate_Wood").Single();
                var mesh = node.GetMesh();
                CollectionAssert.AreEquivalent(new[] { 4, 3 }, Enumerable.Range(0, mesh.GetPolygonCount()).Select(mesh.GetPolygonSize), "one node holds the quad and the triangle");
                Assert.AreEqual(1, node.GetMaterialCount());
            }
            CollectionAssert.AreEquivalent(new[] { (MeshTopology.Quads, "Wood"), (MeshTopology.Triangles, "Wood") }, Slots(Renderer(instance, "Crate_Wood")));
            foreach (string prefab in new[] { variant, copy })
                InPrefab(prefab, root =>
                {
                    CollectionAssert.AreEquivalent(new[] { (MeshTopology.Quads, "Wood"), (MeshTopology.Triangles, "Steel") }, Slots(Renderer(root, "Crate_Wood")), prefab);
                    CollectionAssert.AreEquivalent(new[] { (MeshTopology.Quads, "Metal") }, Slots(Renderer(root, "Crate_Metal")), prefab);
                });
        }

        [Test]
        public void TheQuadsAndTheTrianglesOfOneSlotSplitApartAreWrittenOnceEach()
        {
            // Two quads and between them a triangle whose corners are all theirs, on the file's one Wood slot; the
            // renderer shows Steel on the triangle.
            var (path, instance) = Model(new[] { 0, 1, 2, 3, 4, 6, 5, 2, 1, 4, 2 }, new[] { 4, 4, 3 }, new[] { 0, 0, 0 }, keepQuads: true);
            var steel = new Material(Shader.Find("Standard")) { name = "Steel" };
            AssetDatabase.CreateAsset(steel, folder + "/Steel.mat");
            var crate = Renderer(instance, "Crate");
            var own = crate.sharedMaterials;
            own[Slots(crate).IndexOf((MeshTopology.Triangles, "Wood"))] = steel;
            crate.sharedMaterials = own;
            PrefabUtility.RecordPrefabInstancePropertyModifications(crate);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            using (var saved = FbxSourceDocument.Load(Path.GetFullPath(path)))
                foreach (var (name, sizes) in new[] { ("Crate_Wood", new[] { 4, 4 }), ("Crate_Steel", new[] { 3 }) })
                {
                    var mesh = FbxStructureEdit.FindNodes(saved.Scene, name).Single().GetMesh();
                    CollectionAssert.AreEqual(sizes, Enumerable.Range(0, mesh.GetPolygonCount()).Select(mesh.GetPolygonSize), $"{name}: its own polygons, as the file had them");
                }
            CollectionAssert.AreEqual(new[] { (MeshTopology.Quads, "Wood") }, Slots(Renderer(instance, "Crate_Wood")));
            CollectionAssert.AreEqual(new[] { (MeshTopology.Triangles, "Steel") }, Slots(Renderer(instance, "Crate_Steel")));
        }

        [Test]
        public void APartEditedIntoTrianglesTakesOneMaterialFromTheSave()
        {
            var (path, instance) = MixedModel();
            var ctx = new UvToolContext();
            ctx.Refresh(instance.GetComponent<LODGroup>());
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);
            // As a UV2 seam along the quad's diagonal leaves it: written from Unity's triangles, one submesh again.
            var part = Renderer(instance, "Crate_Wood").GetComponent<MeshFilter>().sharedMesh;
            for (int s = 0; s < part.subMeshCount; s++) part.SetTriangles(part.GetTriangles(s), s);

            ctx.Assets.ExportFbxPublic(true);

            var written = Renderer(instance, "Crate_Wood");
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(written.GetComponent<MeshFilter>().sharedMesh));
            CollectionAssert.AreEqual(new[] { (MeshTopology.Triangles, "Wood") }, Slots(written), "drawn once");
        }

        [Test]
        public void APartWithAMaterialOnItsQuadsAndAnotherOnItsTrianglesIsRefused()
        {
            var (path, instance) = MixedModel();
            var ctx = new UvToolContext();
            ctx.Refresh(instance.GetComponent<LODGroup>());
            SplitCrate(ctx);
            var steel = new Material(Shader.Find("Standard")) { name = "Steel" };
            created.Add(steel);
            var part = Renderer(instance, "Crate_Wood");
            part.sharedMaterials = new[] { part.sharedMaterial, steel };
            var all = ctx.MeshEntries.Where(e => e.renderer != null)
                .Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();

            using var plan = FbxStructureWrite.Plan(path, all, 0);

            Assert.That(plan.refusals, Has.Some.Contains("'Crate_Wood': its quads and its triangles share one material slot"), "the file would keep Wood on both");
        }

        [Test]
        public void AVariantsLayerForTheSplitNodeGoesToItsParts()
        {
            var (path, instance) = Model();
            string variant = PrefabOf(path, false, "Variant");
            var contents = PrefabUtility.LoadPrefabContents(variant);
            var crate = Renderer(contents, "Crate").gameObject;
            crate.layer = 2;
            crate.tag = "Respawn";
            GameObjectUtility.SetStaticEditorFlags(crate, StaticEditorFlags.BatchingStatic);
            PrefabUtility.SaveAsPrefabAsset(contents, variant);
            PrefabUtility.UnloadPrefabContents(contents);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            InPrefab(variant, root =>
            {
                foreach (var name in new[] { "Crate_Wood", "Crate_Metal" })
                {
                    var part = Renderer(root, name).gameObject;
                    Assert.AreEqual(2, part.layer, $"{name} takes the variant's layer for the split node (only its GameObject was changed)");
                    Assert.IsTrue(part.CompareTag("Respawn"), $"{name}: and its tag");
                    Assert.AreEqual(StaticEditorFlags.BatchingStatic, GameObjectUtility.GetStaticEditorFlags(part), $"{name}: and its static flags");
                }
            });
        }

        [Test]
        public void AVariantWithoutTheSplitNodesRendererGetsPartsThatDrawNothing()
        {
            var (path, instance) = Model();
            string variant = PrefabOf(path, false, "Variant");
            var contents = PrefabUtility.LoadPrefabContents(variant);
            UnityEngine.Object.DestroyImmediate(Renderer(contents, "Crate"));
            PrefabUtility.SaveAsPrefabAsset(contents, variant);
            PrefabUtility.UnloadPrefabContents(contents);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            InPrefab(variant, root =>
            {
                foreach (var name in new[] { "Crate_Wood", "Crate_Metal" })
                    Assert.IsFalse(Renderer(root, name).enabled, $"{name} draws nothing, as the variant's split node did not");
            });
        }

        [Test]
        public void AVariantsSwitchedOffSplitNodeKeepsItsPartsOffAndTheirProbeAnchor()
        {
            var (path, instance) = Model();
            string variant = PrefabOf(path, false, "Variant");
            var contents = PrefabUtility.LoadPrefabContents(variant);
            var crate = Renderer(contents, "Crate");
            crate.probeAnchor = contents.transform.Find("Other");
            crate.gameObject.SetActive(false);
            // The variant clears the metal slot on purpose.
            var cleared = crate.sharedMaterials;
            cleared[Array.FindIndex(cleared, m => m != null && m.name == "Metal")] = null;
            crate.sharedMaterials = cleared;
            PrefabUtility.SaveAsPrefabAsset(contents, variant);
            PrefabUtility.UnloadPrefabContents(contents);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            InPrefab(variant, root =>
            {
                foreach (string name in new[] { "Crate_Metal", "Crate_Wood" })
                {
                    var part = root.GetComponentsInChildren<MeshRenderer>(true).Single(r => r.name == name);
                    Assert.IsFalse(part.gameObject.activeInHierarchy, $"{name}: the variant switched the split node off, so its part stays off");
                    Assert.AreEqual(root.transform.Find("Other"), part.probeAnchor, $"{name}: the anchor is the variant's own Other, found again");
                }
                Assert.IsNull(root.GetComponentsInChildren<MeshRenderer>(true).Single(r => r.name == "Crate_Metal").sharedMaterial,
                    "the slot the variant cleared stays cleared on its part");
            });
        }

        [Test]
        public void AHiddenCopyOfTheSplitNodeStaysHidden()
        {
            var (path, instance) = Model();
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            Renderer(go, "Crate").enabled = false;
            // And its metal slot emptied on purpose.
            var emptied = Renderer(go, "Crate").sharedMaterials;
            emptied[Array.FindIndex(emptied, m => m != null && m.name == "Metal")] = null;
            Renderer(go, "Crate").sharedMaterials = emptied;
            string copy = folder + "/Hidden.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, copy);
            UnityEngine.Object.DestroyImmediate(go);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            InPrefab(copy, root =>
            {
                foreach (var name in new[] { "Crate_Wood", "Crate_Metal" })
                    Assert.IsFalse(Renderer(root, name).enabled, $"{name} is hidden as the object it replaced was");
                Assert.IsNull(Renderer(root, "Crate_Metal").sharedMaterial, "the emptied slot stays empty on its part");
                Assert.AreEqual("Wood", Renderer(root, "Crate_Wood").sharedMaterial.name);
            });
        }

        [Test]
        public void ACopyOfTheSplitNodeWithoutItsRendererGetsPartsThatDrawNothing()
        {
            var (path, instance) = Model();
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            UnityEngine.Object.DestroyImmediate(Renderer(go, "Crate"));
            string copy = folder + "/Unrendered.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, copy);
            UnityEngine.Object.DestroyImmediate(go);
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            SplitCrate(ctx);

            ctx.Assets.ExportFbxPublic(true);

            InPrefab(copy, root =>
            {
                foreach (var name in new[] { "Crate_Wood", "Crate_Metal" })
                    Assert.IsFalse(Renderer(root, name).enabled, $"{name} draws nothing, as the object it replaced did not");
            });
        }

        [Test]
        public void ASaveWithoutEveryPartOfASplitIsRefused()
        {
            var (path, instance) = Model();
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            SplitCrate(ctx);
            var left = ctx.MeshEntries.Where(e => e.renderer != null && e.renderer.name != "Crate_Metal")
                .Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();

            using var plan = FbxStructureWrite.Plan(path, left, 0);

            Assert.That(plan.refusals, Has.Some.Contains("'Crate_Metal'"), "the save would take the left-out submesh's faces out of the file");
        }

        [Test]
        public void APartWhoseMaterialWasClearedIsRefused()
        {
            var (path, instance) = Model();
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            SplitCrate(ctx);
            Renderer(instance, "Crate_Metal").sharedMaterial = null;
            var all = ctx.MeshEntries.Where(e => e.renderer != null)
                .Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();

            using var plan = FbxStructureWrite.Plan(path, all, 0);

            Assert.That(plan.refusals, Has.Some.Contains("'Crate_Metal': the part has no material"), "the part would keep the source's material");
        }

        [Test]
        public void APartLeftOutIsMissedEvenWhenAnotherPartHasItsName()
        {
            // Two submeshes of one material make two parts of one name: the save of one is not the split.
            string id = Guid.NewGuid().ToString("N");
            var source = new MeshMergeRecords.Part { meshName = "Crate", nodeName = "Crate" };
            for (int submesh = 0; submesh < 2; submesh++)
            {
                var mesh = new Mesh { name = "Crate_Wood" };
                created.Add(mesh);
                MeshSplitRecords.Add(new MeshSplitRecords.Record { part = mesh, fbxPath = folder + "/model.fbx", source = source, name = "Crate_Wood", submesh = submesh, splitId = id });
            }
            var plan = new FbxStructurePlan();
            var split = new FbxStructurePlan.Split { source = source, splitId = id };
            split.parts.Add(new FbxStructurePlan.SplitPart { name = "Crate_Wood", submeshes = new[] { 0 } });
            typeof(FbxStructureWrite).GetMethod("RequireEveryPart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Invoke(null, new object[] { plan, split });
            StringAssert.Contains("are not in this save", plan.refusals.Single());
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

        [Test]
        public void APartNamedLikeAMeshElsewhereInTheFileIsRefused()
        {
            using var manager = FbxManager.Create();
            var scene = FbxScene.Create(manager, "Names");
            var data = new FbxMeshData { controlPoints = new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, polygonSizes = new[] { 3 }, polygonVertices = new[] { 0, 1, 2 } };
            var group = FbxNode.Create(scene, "Group");
            scene.GetRootNode().AddChild(group);
            var crate = FbxNode.Create(scene, "Crate");
            crate.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, "Crate", data));
            scene.GetRootNode().AddChild(crate);
            var other = FbxNode.Create(scene, "Crate_Wood");
            other.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, "Crate_Wood", data));
            group.AddChild(other);
            var method = typeof(FbxStructureWrite).GetMethod("MeshNamed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            Assert.IsTrue((bool)method.Invoke(null, new object[] { scene.GetRootNode(), "Crate_Wood", crate }), "a mesh of that name under another parent");
            Assert.IsFalse((bool)method.Invoke(null, new object[] { scene.GetRootNode(), "Crate", crate }), "the split node itself does not count");
            Assert.IsFalse((bool)method.Invoke(null, new object[] { scene.GetRootNode(), "Group", crate }), "a node without a mesh does not count");
        }

        [Test]
        public void PartsOfTwoSplitsUnderOneNameAreRefused()
        {
            // Node A with material B_C and node A_B with material C both make a part A_B_C.
            var first = new FbxStructurePlan.Split { source = new MeshMergeRecords.Part { meshName = "A", nodeName = "A" } };
            first.parts.Add(new FbxStructurePlan.SplitPart { name = "A_B_C", submeshes = new[] { 0 } });
            var second = new FbxStructurePlan.Split { source = new MeshMergeRecords.Part { meshName = "A_B", nodeName = "A_B" } };
            second.parts.Add(new FbxStructurePlan.SplitPart { name = "A_B_C", submeshes = new[] { 1 } });
            var method = typeof(FbxStructureWrite).GetMethod("RequireDistinctPartNames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(
                () => method.Invoke(null, new object[] { new List<FbxStructurePlan.Split> { first, second } }));

            Assert.IsInstanceOf<FbxStructureRefusalException>(thrown.InnerException);
            StringAssert.Contains("'A_B_C' would be the name of a part of 'A' and of 'A_B'", thrown.InnerException.Message);
        }
    }
}
#endif
