// MaterialSlotConsumersTests.cs — a save that gives a mesh other submeshes than it had: the renderers with
// materials of their own keep each material on the faces it was on.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Change = SashaRX.MeshLab.MaterialSlotConsumers.Change;
using Layout = SashaRX.MeshLab.MaterialSlotConsumers.Layout;

namespace SashaRX.MeshLab.Tests
{
    public class MaterialSlotConsumersTests
    {
        const MeshTopology Q = MeshTopology.Quads, T = MeshTopology.Triangles;

        static string[] Moved(Layout from, Layout to, params string[] own)
            => new Change(from, to).Moved(own, Enumerable.Range(0, to.Count).Select(s => "model " + to.Material(s)).ToArray());

        [Test]
        public void TheTrianglesOfASlotTakeTheMaterialOfItsQuads()
        {
            var before = new Layout(("wood", Q), ("metal", Q));
            // Whatever the order the import puts them in.
            CollectionAssert.AreEqual(new[] { "a", "a", "b" }, Moved(before, new Layout(("wood", Q), ("wood", T), ("metal", Q)), "a", "b"));
            CollectionAssert.AreEqual(new[] { "a", "b", "b" }, Moved(before, new Layout(("wood", Q), ("metal", T), ("metal", Q)), "a", "b"));
            CollectionAssert.AreEqual(new[] { "a", "a", "b", "b" }, Moved(before, new Layout(("wood", T), ("wood", Q), ("metal", Q), ("metal", T)), "a", "b"));
            CollectionAssert.AreEqual(new[] { "b", "b", "a" }, Moved(before, new Layout(("metal", Q), ("metal", T), ("wood", Q)), "a", "b"));
        }

        [Test]
        public void ASlotThatLostASubmeshLeavesNoMaterialOver()
        {
            var before = new Layout(("wood", Q), ("wood", T), ("metal", T));
            // The triangle's own material goes with the triangles.
            CollectionAssert.AreEqual(new[] { "quads", "b" }, Moved(before, new Layout(("wood", Q), ("metal", T)), "quads", "triangles", "b"));
            CollectionAssert.AreEqual(new[] { "triangles", "b" }, Moved(before, new Layout(("wood", T), ("metal", T)), "quads", "triangles", "b"));
            CollectionAssert.AreEqual(new[] { "quads", "triangles" }, Moved(before, new Layout(("wood", Q), ("wood", T)), "quads", "triangles", "b"));
        }

        [Test]
        public void AMaterialPastTheSubmeshesStaysPastThem()
        {
            var (before, after) = (new Layout(("wood", Q)), new Layout(("wood", Q), ("wood", T)));
            CollectionAssert.AreEqual(new[] { "a", "a", "over" }, Moved(before, after, "a", "over"));
            CollectionAssert.AreEqual(new[] { "a", "over" }, Moved(after, before, "a", "b", "over"));
        }

        [Test]
        public void AListThatWasASlotShortIsFilled()
        {
            var before = new Layout(("wood", Q), ("wood", T), ("metal", T));
            CollectionAssert.AreEqual(new[] { "a", "model metal" }, Moved(before, new Layout(("wood", T), ("metal", T)), "a"),
                "the quads' material on the triangles, the model's where the list tells nothing");
        }

        [Test]
        public void SubmeshesThatStandAsTheyStoodChangeNothing()
        {
            Assert.IsTrue(new Change(new Layout(("wood", Q), ("wood", Q), ("", T)), new Layout(("wood", Q), ("wood", Q), ("", T))).None);
            Assert.IsTrue(new Change(new Layout(("wood", Q), ("metal", Q)), new Layout(("wood", T), ("metal", Q))).None, "all its quads became triangles");
            Assert.IsTrue(new Change(new Layout(("wood", Q), ("metal", Q)), new Layout(("wood", Q), ("other", Q))).None, "the save gave the slot another material");
            Assert.IsFalse(new Change(new Layout(("wood", Q)), new Layout(("wood", Q), ("wood", T))).None);
        }

        [Test]
        public void SlotsOfOneMaterialAreToldApartByTheirFaces()
        {
            // The model's materials are not imported: every slot has the same one.
            Vector3 At(float x) => new Vector3(x, 0, 0);
            var before = new Layout(("", Q), ("", Q), ("", Q)) { faces = new[] { new[] { At(0), At(1) }, new[] { At(2), At(3), At(4), At(5) }, new[] { At(6), At(7) } } };
            Assert.IsTrue(before.Ambiguous);
            Assert.IsFalse(new Layout(("wood", Q), ("metal", T)).Ambiguous);
            // The second slot's first quad is cut, and a face of no old place is in the last.
            var after = new Layout(("", Q), ("", T), ("", Q), ("", Q))
                { faces = new[] { new[] { At(0), At(1) }, new[] { At(2), At(3) }, new[] { At(4), At(5) }, new[] { At(6), At(7), At(9) } } };
            CollectionAssert.AreEqual(new[] { "a", "b", "b", "c" }, Moved(before, after, "a", "b", "c"));
        }

        [Test]
        public void TheTwoSidesOfASheetStayApart()
        {
            // Two slots of one material whose faces stand in the same places: nothing changed, and nothing moves.
            Vector3 At(float x) => new Vector3(x, 0, 0);
            Vector3[][] Sheet() => new[] { new[] { At(0), At(1), At(2) }, new[] { At(0), At(1), At(2) } };
            var before = new Layout(("", Q), ("", Q)) { faces = Sheet() };
            Assert.IsTrue(new Change(before, new Layout(("", Q), ("", Q)) { faces = Sheet() }).None);
            // A quad of the front is cut: its triangles are the front's, as their place in the list says.
            var after = new Layout(("", Q), ("", T), ("", Q)) { faces = new[] { new[] { At(0), At(1) }, new[] { At(2) }, new[] { At(0), At(1), At(2) } } };
            CollectionAssert.AreEqual(new[] { "front", "front", "back" }, Moved(before, after, "front", "back"));
        }

        [Test]
        public void TheQuadsAndTheTrianglesOfOneMaterialMayBeTwoSlots()
        {
            // By the materials the two are one slot; the faces say that the cut quad was not of the triangles' slot.
            Vector3 At(float x) => new Vector3(x, 0, 0);
            var before = new Layout(("", Q), ("", T)) { faces = new[] { new[] { At(0), At(1) }, new[] { At(5) } } };
            Assert.IsTrue(before.Ambiguous);
            var after = new Layout(("", Q), ("", T), ("", T)) { faces = new[] { new[] { At(0) }, new[] { At(1) }, new[] { At(5) } } };
            CollectionAssert.AreEqual(new[] { "a", "a", "b" }, Moved(before, after, "a", "b"));
        }

        [Test]
        public void AsManySubmeshesInOtherPlacesAreAChange()
        {
            var before = new Layout(("wood", Q), ("wood", T), ("metal", Q));
            var after = new Layout(("wood", Q), ("metal", Q), ("metal", T));
            Assert.IsFalse(before.SameShape(after));
            Assert.IsFalse(new Change(before, after).None);
            CollectionAssert.AreEqual(new[] { "a", "b", "b" }, Moved(before, after, "a", "a", "b"));
        }

        [Test]
        public void ACopyIsReadByItsFacesWhateverItsMaterials()
        {
            Vector3 At(float x) => new Vector3(x, 0, 0);
            var file = new Layout(("wood", Q), ("wood", T), ("metal", T)) { faces = new[] { new[] { At(0) }, new[] { At(1) }, new[] { At(5) } } };
            Vector3[][] Copy() => new[] { new[] { At(0), At(1) }, new[] { At(5) } };
            foreach (var copy in new[] { new Layout(("steel", Q), ("steel", T)), new Layout(("metal", Q), ("wood", T)), new Layout(("", Q), ("", T)) })
            {
                copy.faces = Copy();
                var change = new Change(copy, file);
                Assert.IsTrue(change.TakesApart);
                CollectionAssert.AreEqual(new[] { "a", "a", "b" }, change.Moved(new[] { "a", "b" }, new string[0]), copy.Material(0) + ", " + copy.Material(1));
            }
            Assert.IsFalse(new Change(new Layout(("wood", Q)), file).TakesApart, "a copy without the metal");
            Assert.IsFalse(new Change(new Layout(("wood", Q), ("wood", T), ("metal", T), ("glass", T)), file).TakesApart, "a copy with a part more");
        }

        [Test]
        public void SlotsThatNothingTellsApartAreGuessed()
        {
            Vector3 At(float x) => new Vector3(x, 0, 0);
            // A level made again: its two slots have one material in the model, and no face stands where one stood.
            var before = new Layout(("", Q), ("", T)) { faces = new[] { new[] { At(0) }, new[] { At(1) } } };
            Assert.IsTrue(new Change(before, new Layout(("", T), ("", T)) { faces = new[] { new[] { At(8) }, new[] { At(9) } } }).Guessed);
            Assert.IsFalse(new Change(before, new Layout(("", T), ("", T)) { faces = new[] { new[] { At(0), At(8) }, new[] { At(1), At(9) } } }).Guessed);
            Assert.IsTrue(new Change(new Layout(("wood", Q), ("wood", Q), ("wood", T)), new Layout(("wood", T))).Guessed, "one of two slots went");
            // The quads and the triangles of one slot.
            var level = new Change(new Layout(("wood", Q), ("wood", T), ("metal", T)), new Layout(("wood", T), ("metal", T)));
            Assert.IsFalse(level.Guessed);
            CollectionAssert.AreEqual(new[] { "a", "b" }, level.Moved(new[] { "a", "a", "b" }, new string[0]));
        }

        // ── In the project ──

        string folder;
        readonly List<UnityEngine.Object> created = new List<UnityEngine.Object>();

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabSlots_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in created) if (o) UnityEngine.Object.DestroyImmediate(o);
            created.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        // Two quads of Wood and a triangle of Metal, imported with Keep Quads: two submeshes.
        string Model(bool importMaterials = true)
        {
            string path = folder + "/model.fbx";
            MeshSplitFbxTests.WriteModel(Path.GetFullPath(path), new[] { 0, 1, 2, 3, 1, 4, 5, 2, 4, 6, 5 }, new[] { 4, 4, 3 }, new[] { 0, 0, 1 });
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = true;
            importer.keepQuads = true;
            importer.materialImportMode = importMaterials ? ModelImporterMaterialImportMode.ImportViaMaterialDescription : ModelImporterMaterialImportMode.None;
            importer.SaveAndReimport();
            return path;
        }

        static void Run(IEnumerator<float> steps)
        {
            using (steps) while (steps.MoveNext()) { }
        }

        // A save that cuts the first quad in two, as the materials' pass sees it; released: what the save does to the
        // scene's objects between the import and its end.
        static void SaveWithTheFirstQuadCut(string path, IEnumerable<MeshEntry> saved = null, Action<Mesh> released = null,
            IEnumerable<MeshEntry> leftOut = null)
            => Save(path, new[] { 0, 1, 2, 0, 2, 3, 1, 4, 5, 2, 4, 6, 5 }, new[] { 3, 3, 4, 3 }, new[] { 0, 0, 0, 1 }, saved, released, leftOut);

        // A save that leaves the model as Model wrote it: after the cut, the quad is whole again and its submesh of triangles gone.
        static void SaveWithTheQuadsWhole(string path, IEnumerable<MeshEntry> saved = null, Action<Mesh> released = null, IEnumerable<MeshEntry> leftOut = null)
            => Save(path, new[] { 0, 1, 2, 3, 1, 4, 5, 2, 4, 6, 5 }, new[] { 4, 4, 3 }, new[] { 0, 0, 1 }, saved, released, leftOut);

        static void Save(string path, int[] corners, int[] sizes, int[] materials, IEnumerable<MeshEntry> saved = null, Action<Mesh> released = null,
            IEnumerable<MeshEntry> leftOut = null)
        {
            using var slots = MaterialSlotConsumers.Capture(path, saved ?? Array.Empty<MeshEntry>(), null, leftOut);
            if (slots.keepsQuads) Run(slots.FaceSteps());
            MeshSplitFbxTests.WriteModel(Path.GetFullPath(path), corners, sizes, materials);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            Run(slots.PrefabSteps());
            released?.Invoke(Imported(path));
            slots.FitScenes();
        }

        static Mesh Imported(string path) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Single(m => m.name == "Crate");

        static int Slot(Mesh mesh, MeshTopology topology) => Enumerable.Range(0, mesh.subMeshCount).Single(s => mesh.GetTopology(s) == topology);

        // The model's crate with its first quad cut in the scene: three submeshes, the quads' first.
        Mesh Cut(Mesh crate)
        {
            var mesh = UnityEngine.Object.Instantiate(crate);
            mesh.name = crate.name;
            created.Add(mesh);
            var (quads, triangle) = (crate.GetIndices(Slot(crate, Q)), crate.GetIndices(Slot(crate, T)));
            mesh.subMeshCount = 3;
            mesh.SetIndices(quads.Skip(4).ToArray(), Q, 0);
            mesh.SetIndices(new[] { quads[0], quads[1], quads[2], quads[0], quads[2], quads[3] }, T, 1);
            mesh.SetIndices(triangle, T, 2);
            return mesh;
        }

        static MeshEntry Shows(GameObject root, Mesh edit, string path)
        {
            var filter = Crate(root).GetComponent<MeshFilter>();
            filter.sharedMesh = edit;
            if (PrefabUtility.IsPartOfPrefabInstance(filter)) PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
            return new MeshEntry { renderer = Crate(root), meshFilter = filter, fbxMesh = Imported(path), originalMesh = edit, sceneEditMesh = edit };
        }

        GameObject Instance(string path, bool unpack)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            if (unpack) PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            created.Add(go);
            return go;
        }

        Material Asset(string name)
        {
            var material = new Material(Shader.Find("Standard")) { name = name };
            AssetDatabase.CreateAsset(material, folder + "/" + name + ".mat");
            return material;
        }

        static MeshRenderer Crate(GameObject root) => root.GetComponentsInChildren<MeshRenderer>(true).Single(r => r.name == "Crate");

        // Each submesh's topology with the material drawn on it.
        static (MeshTopology, string)[] Drawn(GameObject root)
        {
            var crate = Crate(root);
            var mesh = crate.GetComponent<MeshFilter>().sharedMesh;
            Assert.AreEqual(mesh.subMeshCount, crate.sharedMaterials.Length, "a material for each submesh, and none over");
            return crate.sharedMaterials.Select((m, s) => (mesh.GetTopology(s), m != null ? m.name : "none")).ToArray();
        }

        static void Give(GameObject root, string slot, Material material)
        {
            var crate = Crate(root);
            crate.sharedMaterials = crate.sharedMaterials.Select(m => m.name == slot ? material : m).ToArray();
            if (PrefabUtility.IsPartOfPrefabInstance(crate)) PrefabUtility.RecordPrefabInstancePropertyModifications(crate);
        }

        UvToolContext Context(GameObject instance)
        {
            var group = instance.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.1f, instance.GetComponentsInChildren<MeshRenderer>().Cast<Renderer>().ToArray()) });
            var ctx = new UvToolContext();
            ctx.Refresh(group);
            ctx.Assets.ToolExportPathChooser = (source, intent, overwrite) => source;
            return ctx;
        }

        // The crate's lightmap with a seam along the diagonal of its first quad, saved into the FBX: that quad is two triangles there.
        void SaveWithASeamOnADiagonal(UvToolContext ctx)
        {
            var entry = ctx.MeshEntries.Single(e => e.fbxMesh.name == "Crate");
            var mesh = entry.fbxMesh;
            var triangles = Enumerable.Range(0, mesh.subMeshCount).SelectMany(mesh.GetTriangles).ToArray();
            int quads = Enumerable.Range(0, mesh.subMeshCount).Single(s => mesh.GetTopology(s) == Q);
            int first = Enumerable.Range(0, quads).Sum(s => mesh.GetTriangles(s).Length);
            var (points, min, size) = (mesh.vertices, mesh.bounds.min, mesh.bounds.size);
            var uv = triangles.Select((v, corner) => new Vector2((points[v].x - min.x) / size.x, (points[v].y - min.y) / size.y) * .4f
                + (corner >= first && corner < first + 3 ? new Vector2(.5f, .5f) : Vector2.zero)).ToArray();
            var working = ReverseUvMesh.Copy(mesh, triangles, uv);
            working.name = mesh.name;
            created.Add(working);
            Assert.AreEqual(mesh.subMeshCount, working.subMeshCount, "in Unity the seam makes the quads' submesh triangles");
            entry.repackedMesh = working;
            ctx.Assets.ExportFbxPublic(true);
        }

        [Test]
        public void ASeamOnADiagonalLeavesNoFaceOfAnyObjectWithoutItsMaterial()
        {
            string path = Model();
            Material steel = Asset("Steel"), brass = Asset("Brass");
            string Prefab(string name, bool unpack, bool wood, bool metal)
            {
                var go = Instance(path, unpack);
                if (wood) Give(go, "Wood", steel);
                if (metal) Give(go, "Metal", brass);
                string prefab = folder + "/" + name + ".prefab";
                PrefabUtility.SaveAsPrefabAsset(go, prefab);
                return prefab;
            }
            string copy = Prefab("Copy", true, true, true), woodVariant = Prefab("WoodVariant", false, true, false),
                metalVariant = Prefab("MetalVariant", false, false, true);
            // In the scene: an unpacked object, and an instance of the variant with the other slot changed too.
            var loose = Instance(path, true);
            Give(loose, "Wood", steel);
            var nested = Instance(woodVariant, false);
            Give(nested, "Metal", brass);
            var instance = Instance(path, false);
            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Metal") }, Drawn(instance), "the fixture's submeshes");

            SaveWithASeamOnADiagonal(Context(instance));

            void Shows(GameObject root, string wood, string metal, string what)
                => CollectionAssert.AreEquivalent(new[] { (Q, wood), (T, wood), (T, metal) }, Drawn(root), what);
            void PrefabShows(string prefab, string wood, string metal)
            {
                var root = PrefabUtility.LoadPrefabContents(prefab);
                try
                {
                    Shows(root, wood, metal, prefab);
                    if (prefab == copy) return;
                    var source = PrefabUtility.GetCorrespondingObjectFromSource(Crate(root));
                    var overridden = PrefabUtility.GetPropertyModifications(root).Where(m => m.target == source && m.propertyPath.StartsWith("m_Materials.Array.data", StringComparison.Ordinal));
                    CollectionAssert.AreEquivalent(new[] { "Steel", "Steel" }.Where(_ => prefab == woodVariant).Concat(new[] { "Brass" }.Where(_ => prefab == metalVariant)),
                        overridden.Select(m => m.objectReference.name), prefab + ": the slots it changed, and no other, are its own");
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            Shows(AssetDatabase.LoadAssetAtPath<GameObject>(path), "Wood", "Metal", "the model");
            Shows(instance, "Wood", "Metal", "its instance");
            Shows(loose, "Steel", "Metal", "an unpacked object in the scene");
            Shows(nested, "Steel", "Brass", "an instance of a variant");
            PrefabShows(copy, "Steel", "Brass");
            PrefabShows(woodVariant, "Steel", "Metal");
            PrefabShows(metalVariant, "Wood", "Brass");
        }

        [Test]
        public void WithoutTheModelsMaterialsTheFacesTellTheSlots()
        {
            string path = Model(importMaterials: false);
            var loose = Instance(path, true);
            var mesh = Imported(path);
            var own = new Material[2];
            own[Slot(mesh, Q)] = Asset("Steel");
            own[Slot(mesh, T)] = Asset("Brass");
            Crate(loose).sharedMaterials = own;

            SaveWithTheFirstQuadCut(path);

            CollectionAssert.AreEquivalent(new[] { (Q, "Steel"), (T, "Steel"), (T, "Brass") }, Drawn(loose));
        }

        [Test]
        public void AnObjectThatStillShowsItsEditKeepsTheMaterialsOfTheEdit([Values("Metal", "Steel")] string triangles)
        {
            string path = Model();
            var loose = Instance(path, true);
            var steel = Asset("Steel");
            Give(loose, "Wood", steel);
            if (triangles == "Steel") Give(loose, "Metal", steel);
            var edit = UnityEngine.Object.Instantiate(Imported(path));
            created.Add(edit);
            var entry = Shows(loose, edit, path);

            for (int save = 0; save < 2; save++)
            {
                SaveWithTheFirstQuadCut(path, new[] { entry });
                CollectionAssert.AreEquivalent(new[] { (Q, "Steel"), (T, triangles) }, Drawn(loose), "after save " + (save + 1));
                entry.fbxMesh = Imported(path);
                // The next save compares them with the model's by the submeshes the file has.
                var change = FbxStructureWrite.MaterialChange(entry);
                CollectionAssert.AreEquivalent(new[] { (Q, "Steel"), (T, "Steel"), (T, triangles) },
                    change.materials.Select((m, s) => (entry.fbxMesh.GetTopology(s), m.name)));
            }
            // The save that writes the edit gives the object the file's mesh, whose submeshes it does not change any more.
            SaveWithTheFirstQuadCut(path, new[] { entry }, written => Crate(loose).GetComponent<MeshFilter>().sharedMesh = written);
            CollectionAssert.AreEquivalent(new[] { (Q, "Steel"), (T, "Steel"), (T, triangles) }, Drawn(loose), "with the file's mesh");
        }

        [Test]
        public void AnInstanceThatStillShowsItsEditKeepsTheMaterialsOfTheEdit([Values(false, true)] bool changed)
        {
            // Its list follows the model's, which gets the file's new slots with the import.
            string path = Model();
            var instance = Instance(path, false);
            if (changed) Give(instance, "Metal", Asset("Brass"));
            string metal = changed ? "Brass" : "Metal";
            var edit = UnityEngine.Object.Instantiate(Imported(path));
            created.Add(edit);
            var entry = Shows(instance, edit, path);
            SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh, edit);

            SaveWithTheFirstQuadCut(path, new[] { entry });
            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, metal) }, Drawn(instance), "with its edit");

            // The scene is saved with the file's mesh, and shows the edit again after.
            try
            {
                FbxSceneSaveGuard.Suspend(new[] { instance });
                Assert.AreSame(Imported(path), entry.meshFilter.sharedMesh);
                CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Wood"), (T, metal) }, Drawn(instance), "in the scene's file");
            }
            finally { FbxSceneSaveGuard.Resume(); }
            Assert.AreSame(edit, entry.meshFilter.sharedMesh);
            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, metal) }, Drawn(instance), "with its edit, after the scene's save");

            entry.fbxMesh = Imported(path);
            SaveWithTheFirstQuadCut(path, new[] { entry }, written =>
            {
                entry.meshFilter.sharedMesh = written;
                PrefabUtility.RecordPrefabInstancePropertyModifications(entry.meshFilter);
            });
            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Wood"), (T, metal) }, Drawn(instance), "with the file's mesh");
        }

        [Test]
        public void ALevelTheSaveWritesHasItsMaterialsAlready()
        {
            // A generated object whose mesh takes the place of one the file had under its name: its three materials are for
            // the new submeshes, never for the old two.
            string path = Model();
            var generated = Instance(path, true);
            var materials = new[] { Asset("Steel"), Asset("Brass"), Asset("Glass") };
            var level = Cut(Imported(path));
            Crate(generated).GetComponent<MeshFilter>().sharedMesh = level;
            Crate(generated).sharedMaterials = materials;
            var entry = new MeshEntry { renderer = Crate(generated), meshFilter = Crate(generated).GetComponent<MeshFilter>(), originalMesh = level };

            SaveWithTheFirstQuadCut(path, new[] { entry }, written => entry.meshFilter.sharedMesh = written);

            CollectionAssert.AreEqual(materials, Crate(generated).sharedMaterials);
        }

        [Test]
        public void MaterialsExchangedInTheFileMoveNoOtherObjects([Values(false, true)] bool cutToo)
        {
            // The edited object is an unpacked one with a name of its own: the save finds its node by the mesh.
            string path = Model();
            var other = Instance(path, true);
            Give(other, "Wood", Asset("Steel"));
            Give(other, "Metal", Asset("Brass"));
            string copy = folder + "/Copy.prefab";
            PrefabUtility.SaveAsPrefabAsset(other, copy);
            var edited = Instance(path, true);
            var crate = Crate(edited);
            crate.name = "Crate (1)";
            crate.sharedMaterials = crate.sharedMaterials.Reverse().ToArray();
            var ctx = Context(edited);

            if (cutToo) SaveWithASeamOnADiagonal(ctx); else ctx.Assets.ExportFbxPublic(true);

            (MeshTopology, string)[] Expected(string quads, string triangle)
                => cutToo ? new[] { (Q, quads), (T, quads), (T, triangle) } : new[] { (Q, quads), (T, triangle) };
            CollectionAssert.AreEquivalent(Expected("Metal", "Wood"), Drawn(AssetDatabase.LoadAssetAtPath<GameObject>(path)), "the model");
            crate.name = "Crate";
            CollectionAssert.AreEquivalent(Expected("Metal", "Wood"), Drawn(edited), "the object it was changed on");
            CollectionAssert.AreEquivalent(Expected("Steel", "Brass"), Drawn(other), "another object");
            CollectionAssert.AreEquivalent(Expected("Steel", "Brass"), Drawn(AssetDatabase.LoadAssetAtPath<GameObject>(copy)), "a prefab");
        }

        [Test]
        public void AModelWithoutKeepQuadsKeepsEveryList()
        {
            string path = Model(importMaterials: false);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.keepQuads = false;
            importer.SaveAndReimport();
            var loose = Instance(path, true);
            var own = new[] { Asset("Steel"), Asset("Brass") };
            Crate(loose).sharedMaterials = own;
            Assert.AreEqual(2, Imported(path).subMeshCount, "the fixture's submeshes");

            // The first slot has no polygon left.
            Save(path, new[] { 4, 6, 5 }, new[] { 3 }, new[] { 1 });

            CollectionAssert.AreEqual(own, Crate(loose).sharedMaterials);
        }

        [Test]
        public void ObjectsThatShareAnEditGetTheFilesSlotsWithItsMesh([Values(false, true)] bool cutInTheScene)
        {
            string path = Model();
            var loose = Instance(path, true);
            Give(loose, "Wood", Asset("Steel"));
            var edit = cutInTheScene ? Cut(Imported(path)) : UnityEngine.Object.Instantiate(Imported(path));
            created.Add(edit);
            var entry = Shows(loose, edit, path);
            if (cutInTheScene)
            {
                var materials = Crate(loose).sharedMaterials;
                Crate(loose).sharedMaterials = new[] { materials.Single(m => m.name == "Steel"), materials.Single(m => m.name == "Steel"), materials.Single(m => m.name == "Metal") };
            }
            var duplicate = UnityEngine.Object.Instantiate(loose);
            created.Add(duplicate);

            SaveWithTheFirstQuadCut(path, new[] { entry }, written =>
            {
                Crate(loose).GetComponent<MeshFilter>().sharedMesh = written;
                Crate(duplicate).GetComponent<MeshFilter>().sharedMesh = written;
            });

            foreach (var root in new[] { loose, duplicate })
                CollectionAssert.AreEquivalent(new[] { (Q, "Steel"), (T, "Steel"), (T, "Metal") }, Drawn(root), root.name);
        }

        [Test]
        public void TheRelinkMovesNoListThatTheSaveMoves()
        {
            string path = Model();
            var loose = Instance(path, true);
            var copy = UnityEngine.Object.Instantiate(Imported(path));
            created.Add(copy);
            var entry = Shows(loose, copy, path);
            var expected = new[] { (Q, "Wood"), (T, "Wood"), (T, "Metal") };

            SaveWithTheFirstQuadCut(path, new[] { entry }, written =>
            {
                FbxExport.ShowImported(entry.meshFilter, written, path);
                Assert.AreEqual(2, Crate(loose).sharedMaterials.Length, "the mesh alone: the save has the materials to move yet");
            });
            CollectionAssert.AreEquivalent(expected, Drawn(loose), "after the save");

            // With no save under way the relink gives the model's materials itself.
            var materials = Crate(loose).sharedMaterials;
            entry.meshFilter.sharedMesh = copy;
            Crate(loose).sharedMaterials = Enumerable.Range(0, 2).Select(s => materials.First(m => m.name == (copy.GetTopology(s) == Q ? "Wood" : "Metal"))).ToArray();
            FbxExport.ShowImported(entry.meshFilter, Imported(path), path);
            CollectionAssert.AreEquivalent(expected, Drawn(loose), "after a relink alone");
        }

        [Test]
        public void AnObjectOfAGeneratedLevelTakesTheModelsMaterialsWithTheFilesMesh()
        {
            // A level the save leaves out (its mesh is not ticked). The file has a mesh of its name, and no submesh of it
            // changes: the relink is all that comes to the object.
            string path = Model();
            var generated = Instance(path, true);
            var materials = Crate(generated).sharedMaterials.ToDictionary(m => m.name);
            var level = Cut(Imported(path));
            var filter = Crate(generated).GetComponent<MeshFilter>();
            filter.sharedMesh = level;
            Crate(generated).sharedMaterials = new[] { materials["Wood"], materials["Wood"], materials["Metal"] };
            var duplicate = UnityEngine.Object.Instantiate(generated);
            created.Add(duplicate);
            var entry = new MeshEntry { renderer = Crate(generated), meshFilter = filter, fbxMesh = level, originalMesh = level };

            GameObject late = null;
            SaveWithTheQuadsWhole(path, leftOut: new[] { entry }, released: written =>
            {
                // One more while the save is on its way.
                late = UnityEngine.Object.Instantiate(generated);
                created.Add(late);
                foreach (var root in new[] { generated, duplicate, late })
                    FbxExport.ShowImported(Crate(root).GetComponent<MeshFilter>(), written, path);
            });

            foreach (var root in new[] { generated, duplicate, late })
                CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Metal") }, Drawn(root), root.name);
        }

        [Test]
        public void AnObjectOfALevelWithTheFilesSlotsKeepsItsMaterials()
        {
            // The level has the submeshes the save gives the mesh of its name: the relink has nothing to do to its objects, and
            // the pass over the scenes nothing to move, also for one duplicated while the save is on its way.
            string path = Model();
            var generated = Instance(path, true);
            SaveWithTheFirstQuadCut(path);
            var level = UnityEngine.Object.Instantiate(Imported(path));
            level.name = "Crate";
            created.Add(level);
            SaveWithTheQuadsWhole(path);
            var filter = Crate(generated).GetComponent<MeshFilter>();
            filter.sharedMesh = level;
            var given = new[] { Asset("Steel"), Asset("Brass"), Asset("Glass") };
            Crate(generated).sharedMaterials = given;
            var entry = new MeshEntry { renderer = Crate(generated), meshFilter = filter, originalMesh = level };

            GameObject late = null;
            SaveWithTheFirstQuadCut(path, new[] { entry }, written =>
            {
                late = UnityEngine.Object.Instantiate(generated);
                created.Add(late);
                foreach (var root in new[] { generated, late })
                    FbxExport.ShowImported(Crate(root).GetComponent<MeshFilter>(), written, path);
            });

            CollectionAssert.AreEqual(given, Crate(generated).sharedMaterials);
            CollectionAssert.AreEqual(given, Crate(late).sharedMaterials);
        }

        [Test]
        public void AnObjectInNoLoadedSceneTakesTheModelsMaterialsWithTheMesh()
        {
            // As in Prefab Mode: the pass over the scenes does not come to it.
            string path = Model();
            var staged = Instance(path, true);
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                SceneManager.MoveGameObjectToScene(staged, scene);
                var copy = UnityEngine.Object.Instantiate(Imported(path));
                created.Add(copy);
                var entry = Shows(staged, copy, path);

                SaveWithTheFirstQuadCut(path, new[] { entry }, written => FbxExport.ShowImported(entry.meshFilter, written, path));

                CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Wood"), (T, "Metal") }, Drawn(staged));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void AVariantThatShowsAnotherMeshKeepsItsMaterialsOnIt()
        {
            string path = Model();
            var other = UnityEngine.Object.Instantiate(Imported(path));
            AssetDatabase.CreateAsset(other, folder + "/Other.asset");
            var instance = Instance(path, false);
            Crate(instance).GetComponent<MeshFilter>().sharedMesh = other;
            PrefabUtility.RecordPrefabInstancePropertyModifications(Crate(instance).GetComponent<MeshFilter>());
            string variant = folder + "/Other.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variant);
            // And one that changed a slot too.
            var changed = Instance(variant, false);
            Give(changed, "Wood", Asset("Steel"));
            // The model the save works on: its mesh is of another file, and is no part of what is written.
            var entry = new MeshEntry { renderer = Crate(instance), meshFilter = Crate(instance).GetComponent<MeshFilter>(), fbxMesh = other, originalMesh = other };

            SaveWithTheFirstQuadCut(path, leftOut: new[] { entry });

            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Metal") }, Drawn(AssetDatabase.LoadAssetAtPath<GameObject>(variant)), "the variant");
            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Metal") }, Drawn(instance), "an instance of the model");
            CollectionAssert.AreEquivalent(new[] { (Q, "Steel"), (T, "Metal") }, Drawn(changed), "an instance of the variant");
        }

        [Test]
        public void AVariantThatShowsAnotherMeshKeepsTheMaterialOfASlotItsPrefabLoses()
        {
            string path = Model();
            SaveWithTheFirstQuadCut(path);
            // A prefab made by hand, with a material for each submesh, and a variant that shows a mesh of its own under them.
            var loose = Instance(path, true);
            Crate(loose).sharedMaterials = new[] { Asset("Steel"), Asset("Brass"), Asset("Glass") };
            string prefab = folder + "/Base.prefab";
            PrefabUtility.SaveAsPrefabAsset(loose, prefab);
            var other = UnityEngine.Object.Instantiate(Imported(path));
            AssetDatabase.CreateAsset(other, folder + "/Other.asset");
            var instance = Instance(prefab, false);
            Crate(instance).GetComponent<MeshFilter>().sharedMesh = other;
            PrefabUtility.RecordPrefabInstancePropertyModifications(Crate(instance).GetComponent<MeshFilter>());
            string variant = folder + "/Other.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variant);
            var drawn = Drawn(instance);

            SaveWithTheQuadsWhole(path);

            Assert.AreEqual(2, Drawn(AssetDatabase.LoadAssetAtPath<GameObject>(prefab)).Length, "the prefab");
            CollectionAssert.AreEqual(drawn, Drawn(AssetDatabase.LoadAssetAtPath<GameObject>(variant)), "the variant");
            CollectionAssert.AreEqual(drawn, Drawn(instance), "an instance of the prefab");
        }

        [Test]
        public void AnOverrideOfASlotThatWentHoldsNoOther()
        {
            // The override has the material that the slot after it moves under: the list is right as it is, and yet not the model's.
            string path = Model();
            // The second quad cut: the first face of Wood stays a quad, and so its slot before the triangles'.
            Save(path, new[] { 0, 1, 2, 3, 1, 4, 5, 1, 5, 2, 4, 6, 5 }, new[] { 4, 3, 3, 3 }, new[] { 0, 0, 0, 1 });
            var instance = Instance(path, false);
            var mesh = Imported(path);
            var materials = Crate(instance).sharedMaterials;
            int cut = Enumerable.Range(0, mesh.subMeshCount).Single(s => mesh.GetTopology(s) == T && materials[s].name == "Wood");
            materials[cut] = materials.Single(m => m.name == "Metal");
            Crate(instance).sharedMaterials = materials;
            PrefabUtility.RecordPrefabInstancePropertyModifications(Crate(instance));

            SaveWithTheQuadsWhole(path);

            Assume.That(Crate(AssetDatabase.LoadAssetAtPath<GameObject>(path)).sharedMaterials[cut].name, Is.EqualTo("Metal"), "the slot Metal moved under");
            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Metal") }, Drawn(instance));
            var source = PrefabUtility.GetCorrespondingObjectFromSource(Crate(instance));
            Assert.IsFalse(PrefabUtility.GetPropertyModifications(instance).Any(m => m.target == source && m.propertyPath.StartsWith("m_Materials", StringComparison.Ordinal)),
                "no slot of its own");
        }

        [Test]
        public void AnObjectWithoutASlotIsSavedWithoutOne()
        {
            string path = Model();
            var loose = Instance(path, true);
            var edit = UnityEngine.Object.Instantiate(Imported(path));
            created.Add(edit);
            var entry = Shows(loose, edit, path);
            SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh, edit);
            Crate(loose).sharedMaterials = Array.Empty<Material>();
            SaveWithTheFirstQuadCut(path, new[] { entry });

            try
            {
                FbxSceneSaveGuard.Suspend(new[] { loose });
                Assert.AreSame(Imported(path), entry.meshFilter.sharedMesh);
                Assert.IsEmpty(Crate(loose).sharedMaterials);
            }
            finally { FbxSceneSaveGuard.Resume(); }
        }

        [Test]
        public void AnUnpackedModelTakesItsNewSlotAndTheNextSaveHasNothingAgainstIt()
        {
            string path = Model();
            var instance = Instance(path, true);
            var ctx = Context(instance);

            SaveWithASeamOnADiagonal(ctx);

            CollectionAssert.AreEquivalent(new[] { (Q, "Wood"), (T, "Wood"), (T, "Metal") }, Drawn(instance));
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(Crate(instance).GetComponent<MeshFilter>().sharedMesh), "the written mesh");
            var group = ctx.MeshEntries.Select(e => (e, ctx.Assets.GetResultMesh(e))).Where(p => p.Item2 != null).ToList();
            using var plan = FbxStructureWrite.Plan(path, group, 0);
            Assert.IsEmpty(plan.refusals);
            Assert.IsEmpty(plan.materials, "the object shows what the file has");
        }
    }
}
#endif
