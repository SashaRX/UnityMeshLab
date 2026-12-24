// FbxUnitsTests.cs — a model's FBX converted to metres (FbxUnits, Prepare Fix's Convert to Metres): the comparison of the
// two trial imports on meshes made here, and with the FBX SDK the conversion of a file's lengths, then a whole Fix over an
// imported model with a prefab made of it: every place, size, mesh, ID and curve in Unity as it was, the file in metres.

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using Autodesk.Fbx;
#endif

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxUnitsCompareTests
    {
        static Mesh Quad(Action<Mesh> change = null)
        {
            var mesh = new Mesh
            {
                name = "Quad",
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up },
                normals = Enumerable.Repeat(Vector3.back, 4).ToArray(),
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                uv2 = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                triangles = new[] { 0, 2, 1, 0, 3, 2 },
            };
            change?.Invoke(mesh);
            return mesh;
        }

        static string Difference(Action<Mesh> change, out FbxUnitsNotes notes, bool generated = false, bool numbered = false)
        {
            Mesh was = Quad(), now = Quad(change);
            try { return FbxUnits.Difference(was, now, FbxUnits.PlaceTolerance, generated, numbered, out notes); }
            finally
            {
                UnityEngine.Object.DestroyImmediate(was);
                UnityEngine.Object.DestroyImmediate(now);
            }
        }

        [Test]
        public void ARoundingIsNoDifference()
        {
            Assert.IsNull(Difference(null, out _));
            Assert.IsNull(Difference(m => m.vertices = m.vertices.Select(v => v * 1.000001f).ToArray(), out _));
        }

        [Test]
        public void WhatCanBeSeenIsADifference()
        {
            StringAssert.Contains("move", Difference(m => m.vertices = m.vertices.Select(v => v * 1.001f).ToArray(), out _));
            StringAssert.Contains("faces", Difference(m => m.triangles = new[] { 0, 1, 2, 0, 3, 2 }, out _));
            StringAssert.Contains("shaded", Difference(m => m.normals = Enumerable.Repeat(Vector3.up, 4).ToArray(), out _));
            StringAssert.Contains("UV0", Difference(m => m.uv = m.uv2.Select(uv => uv * .5f).ToArray(), out _));
            StringAssert.Contains("colours", Difference(m => m.colors32 = new Color32[4], out _));
        }

        // The same quad with its vertices in the opposite order and its faces in another.
        static void Renumber(Mesh m)
        {
            Vector2[] uv = m.uv, uv2 = m.uv2;
            m.vertices = m.vertices.Reverse().ToArray();
            m.uv = uv.Reverse().ToArray();
            m.uv2 = uv2.Reverse().ToArray();
            m.triangles = new[] { 0, 1, 3, 2, 3, 1 };
        }

        [Test]
        public void VerticesNumberedAnew_AreNoDifference_UnlessSomethingGoesByTheirNumbers()
        {
            Assert.IsNull(Difference(Renumber, out var notes));
            Assert.AreEqual(FbxUnitsNotes.Renumbered, notes);
            Assert.IsNotNull(Difference(Renumber, out _, numbered: true));
            Assert.IsNotNull(Difference(m => { Renumber(m); m.uv = m.uv.Reverse().ToArray(); }, out _), "with other UVs it looks otherwise");
            Assert.IsNotNull(Difference(m => { Renumber(m); m.triangles = new[] { 0, 3, 1, 2, 3, 1 }; }, out _), "a face turned round");
        }

        [Test]
        public void ACameraOrALightThatWouldShowOtherwise_IsADifference()
        {
            GameObject was = new GameObject("Was", typeof(Camera)), now = new GameObject("Now", typeof(Camera)), empty = new GameObject("Empty");
            GameObject lamp = new GameObject("Lamp", typeof(Light)), dim = new GameObject("Dim", typeof(Light));
            try
            {
                Assert.IsNull(FbxUnits.Viewpoint(was, now));
                Assert.IsNull(FbxUnits.Viewpoint(empty, empty));
                Assert.IsNotNull(FbxUnits.Viewpoint(was, empty));
                now.GetComponent<Camera>().farClipPlane = was.GetComponent<Camera>().farClipPlane * 100;
                StringAssert.Contains("clipping planes", FbxUnits.Viewpoint(was, now));
                Assert.IsNull(FbxUnits.Viewpoint(lamp, dim));
                dim.GetComponent<Light>().range = lamp.GetComponent<Light>().range / 100;
                StringAssert.Contains("light", FbxUnits.Viewpoint(lamp, dim));
            }
            finally { foreach (var o in new[] { was, now, empty, lamp, dim }) UnityEngine.Object.DestroyImmediate(o); }
        }

        [Test]
        public void AHashOfTheFileAnotherToolKeeps_IsFound()
        {
            string path = Path.Combine(Path.GetTempPath(), "meshlab-units-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(path, "abc");
            try
            {
                Assert.IsTrue(FbxUnits.NamesTheFile("{\"hash\":\"900150983CD24FB0D6963F7D28E17F72\"}", path), "the MD5 of abc");
                Assert.IsFalse(FbxUnits.NamesTheFile("{\"hash\":\"900150983CD24FB0D6963F7D28E17F73\"}", path));
                Assert.IsFalse(FbxUnits.NamesTheFile("", path));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void ALightmapUvUnityGeneratesMayBeLaidOutAnew_OneOfTheFileMayNot()
        {
            StringAssert.Contains("UV1", Difference(m => m.uv2 = m.uv2.Select(uv => uv * .5f).ToArray(), out var notes));
            Assert.AreEqual(FbxUnitsNotes.None, notes);
            Assert.IsNull(Difference(m => m.uv2 = m.uv2.Select(uv => uv * .5f).ToArray(), out notes, generated: true));
            Assert.AreEqual(FbxUnitsNotes.LightmapUv, notes);
        }
    }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
    public class FbxUnitsFileTests
    {
        string folder, project;

        [SetUp]
        public void SetUp() => Directory.CreateDirectory(folder = Path.Combine(Path.GetTempPath(), "meshlab-units-test-" + Guid.NewGuid().ToString("N")));

        [TearDown]
        public void TearDown()
        {
            if (project != null) AssetDatabase.DeleteAsset(project);
            project = null;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        // Opens the FBX at path, lets edit change it and, with a target, writes it there as a binary file.
        static void WithScene(string path, Action<FbxScene> edit, string target = null)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Scene");
            using (var importer = FbxImporter.Create(manager, "Read"))
                Assert.IsTrue(importer.Initialize(path, -1, io) && importer.Import(scene));
            edit(scene);
            if (target == null) return;
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(target, format, io) && exporter.SetFileExportVersion("FBX201400") && exporter.Export(scene));
        }

        // The cleanup tests' bench (a quad of one centimetre a side under a dummy, one beside it, a camera, an animated seat),
        // its nodes moved off the origin, turned and scaled, with a pivot.
        string Source()
        {
            string path = Path.Combine(folder, "bench.fbx");
            WithScene(FbxSceneCleanupFileTests.WriteSource(folder), scene =>
            {
                var bench = Find(scene, "Bench");
                bench.LclTranslation.Set(new FbxDouble3(120, 35, -7));
                bench.LclRotation.Set(new FbxDouble3(10, 20, 30));
                bench.LclScaling.Set(new FbxDouble3(50, 50, 50));
                var leg = Find(scene, "Leg");
                leg.LclTranslation.Set(new FbxDouble3(-250, 0, 15));
                leg.LclScaling.Set(new FbxDouble3(80, 80, 80));
            }, path);
            return path;
        }

        static FbxNode Find(FbxScene scene, string name)
        {
            var pending = new System.Collections.Generic.Stack<FbxNode>();
            pending.Push(scene.GetRootNode());
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node.GetName() == name) return node;
                for (int i = 0; i < node.GetChildCount(); i++) pending.Push(node.GetChild(i));
            }
            throw new AssertionException($"no node '{name}'");
        }

        static double Unit(FbxScene scene) => scene.GetGlobalSettings().GetSystemUnit().GetScaleFactor();

        [Test]
        public void EveryLengthOfTheFileIsInMetres_AndNothingElseChanges()
        {
            string source = Source(), target = Path.Combine(folder, "metres.fbx");
            Assert.IsNull(FbxSceneCleanup.Read(source).unitsRefusal);
            FbxPolygonSplitFile.ConvertToMetres(source, target);
            Assert.AreEqual(100, FbxSceneCleanup.Read(target).unit);
            WithScene(source, was => WithScene(target, now =>
            {
                Assert.AreEqual(1, Unit(was), 1e-9);
                Assert.AreEqual(100, Unit(now), 1e-9);
                foreach (string name in new[] { "Bench", "Seat", "Leg", "Cam" })
                {
                    FbxNode a = Find(was, name), b = Find(now, name);
                    var (p, q) = (a.LclTranslation.Get(), b.LclTranslation.Get());
                    Assert.AreEqual(p.X / 100, q.X, 1e-9, name);
                    Assert.AreEqual(p.Y / 100, q.Y, 1e-9, name);
                    Assert.AreEqual(p.Z / 100, q.Z, 1e-9, name);
                    Assert.AreEqual(a.LclScaling.Get().X, b.LclScaling.Get().X, 1e-12, "a scale is no length");
                    Assert.AreEqual(a.LclRotation.Get().Y, b.LclRotation.Get().Y, 1e-12, "nor is a turn");
                }
                FbxMesh leg = Find(was, "Leg").GetMesh(), legNow = Find(now, "Leg").GetMesh();
                Assert.AreEqual(leg.GetControlPointsCount(), legNow.GetControlPointsCount());
                for (int i = 0; i < leg.GetControlPointsCount(); i++)
                    for (int axis = 0; axis < 3; axis++)
                        Assert.AreEqual(leg.GetControlPointAt(i)[axis] / 100, legNow.GetControlPointAt(i)[axis], 1e-8);
            }));
            Assert.AreEqual(1, FbxSceneCleanup.Read(target).animationStacks);
        }

        // The model of Source in a folder of its own under Assets/, and a prefab variant of it that moves the seat and adds a collider.
        string Imported(out string prefab)
        {
            string name = "MeshLabMetres_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            project = "Assets/" + name;
            string model = project + "/SM_Bench.fbx";
            File.Copy(Source(), Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            prefab = project + "/Bench.prefab";
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model));
            try
            {
                var seat = instance.GetComponentsInChildren<Transform>(true).First(t => t.name == "Seat");
                seat.localPosition += new Vector3(.25f, 0, 0);
                seat.gameObject.AddComponent<BoxCollider>();
                PrefabUtility.SaveAsPrefabAsset(instance, prefab);
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
            return model;
        }

        // What a person sees of an object: where each part stands and how large it is, its mesh by its ID, its colliders.
        static string[] Look(string path) => AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<Transform>(true).Select(t =>
        {
            string line = $"{t.name} {V(t.position)} {V(t.eulerAngles)} {V(t.lossyScale)}";
            if (t.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null
                && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(filter.sharedMesh, out string guid, out long id))
                line += $" {guid} {id} {V(t.GetComponent<Renderer>().bounds.min)} {V(t.GetComponent<Renderer>().bounds.max)}";
            if (t.TryGetComponent(out BoxCollider box)) line += $" box {V(box.center)} {V(box.size)}";
            if (t.TryGetComponent(out Camera camera)) line += $" camera {camera.nearClipPlane:F3} {camera.farClipPlane:F3}";
            return line;
        }).ToArray();

        // Rounded to a tenth of a millimetre; + 0 turns a negative zero into zero.
        static string V(Vector3 v) => $"({Math.Round(v.x, 4) + 0:0.####}, {Math.Round(v.y, 4) + 0:0.####}, {Math.Round(v.z, 4) + 0:0.####})";

        static string[] Moves(string model) => AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__"))
            .SelectMany(clip => AnimationUtility.GetCurveBindings(clip).Select(b => (b, curve: AnimationUtility.GetEditorCurve(clip, b))))
            .Select(m => $"{m.b.path} {m.b.propertyName} " + string.Join(" ", new[] { 0f, .25f, .5f, 1f }.Select(t => (Math.Round(m.curve.Evaluate(t), 4) + 0).ToString("0.####"))))
            .OrderBy(l => l, StringComparer.Ordinal).ToArray();

        // Validate's Units alone, as an error.
        static ModelRequirements OnlyUnits()
        {
            var requirements = new ModelRequirements();
            foreach (var row in ModelRequirements.Rows) row.Set(requirements, RequirementLevel.Off);
            requirements.fileUnits = RequirementLevel.Error;
            return requirements;
        }

        static string Lines(PrepareResult run)
            => string.Join("\n", run.Steps.SelectMany(st => st.Report.Lines).Select(l => $"{l.level} {l.subject} {l.check}: {l.message}"));

        [Test]
        public void FixConvertsTheFile_AndTheModelAndItsPrefabLookAsTheyDid()
        {
            string model = Imported(out string prefab);
            string[] look = Look(model), prefabLook = Look(prefab), moves = Moves(model);
            Assert.AreEqual(.01f, ((ModelImporter)AssetImporter.GetAtPath(model)).fileScale, 1e-6f, "the source is in centimetres");
            byte[] source = File.ReadAllBytes(model);
            var steps = new IPrepareStep[] { new ValidateStep(OnlyUnits()), new FixStep(metres: true) };

            var preview = PrepareRunner.Preview(PrepareTarget.ForAsset(model), steps);
            StringAssert.Contains($"Changed '{model}' {ModelRequirements.UnitsCheck}: the file converted from centimetres to metres", Lines(preview));
            CollectionAssert.AreEqual(source, File.ReadAllBytes(model), "a preview changes nothing");
            Assert.IsFalse(preview.BlocksApply, "the Units error waits for the conversion that cures it:\n" + Lines(preview));

            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model), steps);

            StringAssert.Contains($"Changed '{model}' {ModelRequirements.UnitsCheck}", Lines(result));
            Assert.AreEqual(1f, ((ModelImporter)AssetImporter.GetAtPath(model)).fileScale, 1e-6f, Lines(result));
            CollectionAssert.AreEqual(look, Look(model));
            CollectionAssert.AreEqual(prefabLook, Look(prefab));
            CollectionAssert.AreEqual(moves, Moves(model));
            var again = PrepareRunner.Preview(PrepareTarget.ForAsset(model), steps);
            Assert.IsFalse(again.Changes, "once in metres there is nothing to convert:\n" + Lines(again));
            StringAssert.DoesNotContain(ModelRequirements.UnitsCheck, Lines(again));
        }

        [Test]
        public void AModelWithConvertUnitsOff_StaysAsItIs()
        {
            string model = Imported(out _);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.useFileScale = false;
            importer.SaveAndReimport();
            byte[] source = File.ReadAllBytes(model);
            string refusal = FbxUnits.Refusal(importer, FbxSceneCleanup.Read(AssetFilePath.Physical(model)));
            StringAssert.Contains("Convert Units is off", refusal);
            PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(metres: true) });
            CollectionAssert.AreEqual(source, File.ReadAllBytes(model));
        }

        [Test]
        public void AFileSavedAsText_IsNotConverted()
        {
            string model = Imported(out _);
            StringAssert.Contains("ASCII", FbxUnits.Refusal((ModelImporter)AssetImporter.GetAtPath(model), null));
        }

        [Test]
        public void AFileSavedBySomethingElseMeanwhile_IsNotReplaced()
        {
            string source = Source();
            Assert.Throws<IOException>(() => FbxPolygonSplitFile.ConvertToMetres(source, Path.Combine(folder, "metres.fbx"), new byte[32]));
        }
    }
#endif
}
