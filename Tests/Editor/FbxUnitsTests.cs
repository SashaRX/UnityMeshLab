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

namespace SashaRX.MeshLab.Tests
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

        [TestCase("Rig/Hip", "m_LocalPosition.x")]
        [TestCase("", "RootT.x")]
        [TestCase("", "MotionT.z")]
        public void AShortExcursionAfterOneSecondIsDetected(string path, string property)
        {
            var a = new AnimationClip { name = "Take" };
            var b = new AnimationClip { name = "Take" };
            try
            {
                var binding = EditorCurveBinding.FloatCurve(path, path == "" ? typeof(Animator) : typeof(Transform), property);
                AnimationCurve Motion(float x) => new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 0),
                    new Keyframe(1.4f, x), new Keyframe(1.5f, 0), new Keyframe(2, 0));
                AnimationUtility.SetEditorCurve(a, binding, Motion(1));
                AnimationUtility.SetEditorCurve(b, binding, Motion(1));
                Assert.IsNotEmpty(AnimationUtility.GetCurveBindings(a));
                Assert.IsFalse(FbxUnits.ClipChecks(a, b).Any(e => e != null));
                AnimationUtility.SetEditorCurve(b, binding, Motion(1.25f));
                Assert.IsTrue(FbxUnits.ClipChecks(a, b).Any(e => e != null));
            }
            finally { UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b); }
        }

        // Keys a frame apart far from the origin: a rounding of the places counts thirty times over in the tangents.
        [Test]
        public void TheRoundingOfAPlaceFarOut_IsNoOtherCurve()
        {
            var a = new AnimationClip { name = "Take" };
            var b = new AnimationClip { name = "Take" };
            try
            {
                var binding = EditorCurveBinding.FloatCurve("Rig", typeof(Transform), "m_LocalPosition.x");
                AnimationCurve Walk(float place, float slope) => new AnimationCurve(Enumerable.Range(0, 31)
                    .Select(i => new Keyframe(i / 30f, 40f + i / 30f + (i % 2) * place, 1f + slope, 1f + slope)).ToArray());
                AnimationUtility.SetEditorCurve(a, binding, Walk(0, 0));
                AnimationUtility.SetEditorCurve(b, binding, Walk(8e-6f, 5e-4f));
                Assert.IsNull(FbxUnits.ClipChecks(a, b).FirstOrDefault(e => e != null));
                AnimationUtility.SetEditorCurve(b, binding, Walk(0, .1f));
                Assert.IsTrue(FbxUnits.ClipChecks(a, b).Any(e => e != null));
                AnimationUtility.SetEditorCurve(b, binding, Walk(.001f, 0));
                Assert.IsTrue(FbxUnits.ClipChecks(a, b).Any(e => e != null));
            }
            finally { UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b); }
        }

        [Test]
        public void AChangedTangentOrEventIsDetectedWithIdenticalKeyValues()
        {
            var a = new AnimationClip { name = "Take" };
            var b = new AnimationClip { name = "Take" };
            try
            {
                var binding = EditorCurveBinding.FloatCurve("Suit", typeof(SkinnedMeshRenderer), "blendShape.Flex");
                var curve = new AnimationCurve(new Keyframe(0, 0, 0, 0), new Keyframe(1, 100, 0, 0));
                AnimationUtility.SetEditorCurve(a, binding, curve);
                AnimationUtility.SetEditorCurve(b, binding, new AnimationCurve(new Keyframe(0, 0, 0, 25), new Keyframe(1, 100, 0, 0)));
                Assert.IsTrue(FbxUnits.ClipChecks(a, b).Any(e => e != null));
                AnimationUtility.SetEditorCurve(b, binding, curve);
                Assert.IsFalse(FbxUnits.ClipChecks(a, b).Any(e => e != null));
                AnimationUtility.SetAnimationEvents(b, new[] { new AnimationEvent { time = .25f, functionName = "Step" } });
                Assert.IsTrue(FbxUnits.ClipChecks(a, b).Any(e => e != null));
            }
            finally { UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b); }
        }

        [Test]
        public void IdenticalPositionsDoNotHideAChangedSkinOrShapeFrame()
        {
            Mesh Skin(int bone, float weight, Vector3 normal) => Quad(m =>
            {
                m.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                m.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = bone, weight0 = 1f }, 4).ToArray();
                m.AddBlendShapeFrame("Flex", weight, Enumerable.Repeat(Vector3.right, 4).ToArray(),
                    Enumerable.Repeat(normal, 4).ToArray(), new Vector3[4]);
            });
            var a = Skin(0, 100, Vector3.zero);
            var variants = new[] { Skin(1, 100, Vector3.zero), Skin(0, 50, Vector3.zero), Skin(0, 100, Vector3.up) };
            try
            {
                Assert.IsNull(FbxUnits.Difference(a, a, FbxUnits.PlaceTolerance, false, false, out _));
                foreach (var b in variants) Assert.IsNotNull(FbxUnits.Difference(a, b, FbxUnits.PlaceTolerance, false, false, out _));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(a);
                foreach (var b in variants) UnityEngine.Object.DestroyImmediate(b);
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
        // source: another file in its place.
        string Imported(out string prefab, string source = null, string name = "SM_Bench.fbx")
        {
            string own = "MeshLabMetres_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", own);
            project = "Assets/" + own;
            string model = project + "/" + name;
            File.Copy(source ?? Source(), Path.GetFullPath(model));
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

        static string[] ClipIds(string model) => AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal)).Select(c =>
            {
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(c, out string guid, out long id));
                return $"{guid}/{id}/{c.name}";
            }).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        // Source with a second take, which moves Marker, the empty dummy, by 25 cm.
        string WithAMovingMarker()
        {
            string path = Path.Combine(folder, "socket.fbx");
            WithScene(Source(), scene =>
            {
                var marker = Find(scene, "Marker");
                var stack = FbxAnimStack.Create(scene, "Socket");
                var layer = FbxAnimLayer.Create(scene, "Base");
                stack.AddMember(layer);
                marker.LclTranslation.GetCurveNode(layer, true);
                var curve = marker.LclTranslation.GetCurve(layer, "X", true);
                curve.KeyModifyBegin();
                curve.KeySet(curve.KeyAdd(FbxTime.FromSecondDouble(0)), FbxTime.FromSecondDouble(0), 0);
                curve.KeySet(curve.KeyAdd(FbxTime.FromSecondDouble(1)), FbxTime.FromSecondDouble(1), 25);
                curve.KeyModifyEnd();
            }, path);
            return path;
        }

        [Test]
        public void CleanupAfterConversionKeepsAnAnimatedSocketUnlessAnimationIsRemoved()
        {
            string metres = Path.Combine(folder, "socket-m.fbx");
            FbxPolygonSplitFile.ConvertToMetres(WithAMovingMarker(), metres);
            var graph = FbxSceneCleanup.Read(metres);
            var marker = graph.nodes.Single(n => n.name == "Marker");
            Assert.IsTrue(marker.IsDummy && marker.animated);
            Assert.IsFalse(graph.nodes.Single(n => n.name == "Leg").animated);
            var defaults = PrepareRecipe.DefaultCleanup;
            var plan = FbxSceneCleanup.Plan(graph, defaults, metres);
            Assert.IsFalse(plan.edit.models.Contains(marker.id));
            string cleaned = Path.Combine(folder, "cleaned.fbx");
            FbxPolygonSplitFile.ApplyScene(metres, cleaned, plan.edit, graph.contentHash);
            Assert.AreEqual(graph.animationCurves, FbxSceneCleanup.Read(cleaned).animationCurves);
            Assert.IsTrue(FbxSceneCleanup.Plan(graph, defaults | FbxSceneFaults.Animation, metres).edit.models.Contains(marker.id));
        }

        [Test]
        public void FixWithTheDefaultCleanup_KeepsWhatTheAnimationMoves()
        {
            string model = Imported(out _, WithAMovingMarker());
            string[] moves = Moves(model), clips = ClipIds(model);
            Assert.IsTrue(moves.Any(m => m.Contains("Marker") && m.Contains("Position")), "the model must move its empty dummy");

            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: PrepareRecipe.DefaultCleanup, metres: true) });

            Assert.AreEqual(1f, ((ModelImporter)AssetImporter.GetAtPath(model)).fileScale, 1e-6f, Lines(result));
            var left = AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Select(t => t.name).ToArray();
            CollectionAssert.Contains(left, "Marker", Lines(result));
            CollectionAssert.DoesNotContain(left, "Lamp", "the cleanup was made:\n" + Lines(result));
            CollectionAssert.AreEqual(moves, Moves(model));
            CollectionAssert.AreEqual(clips, ClipIds(model));
        }

        [TestCase(ModelImporterAnimationType.Generic)]
        [TestCase(ModelImporterAnimationType.None)]
        public void AModelWhoseAnimationUnityLeavesOut_IsConverted_AndMovesAsBeforeOnceItIsImported(ModelImporterAnimationType rig)
        {
            string model = Imported(out _);
            string[] moves = Moves(model);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            var played = importer.animationType;
            importer.importAnimation = false;
            importer.animationType = rig;
            importer.SaveAndReimport();
            CollectionAssert.IsEmpty(ClipIds(model));

            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(metres: true) });

            importer = (ModelImporter)AssetImporter.GetAtPath(model);
            Assert.AreEqual(1f, importer.fileScale, 1e-6f, Lines(result));
            Assert.IsFalse(importer.importAnimation, "the import settings stay as they were");
            Assert.AreEqual(rig, importer.animationType);
            importer.importAnimation = true;
            importer.animationType = played;
            importer.SaveAndReimport();
            CollectionAssert.AreEqual(moves, Moves(model));
        }

        // Unity can name the clip of such a file after what follows the @; the copies it is checked by have other names.
        [Test]
        public void AFileNamedAfterItsClip_WithRootMotionFromANode_IsConverted()
        {
            string model = Imported(out _, name: "SM_Bench@slide.fbx");
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.animationType = ModelImporterAnimationType.Generic;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.motionNodeName = "Bench/Seat";
            importer.SaveAndReimport();
            string[] moves = Moves(model), clips = ClipIds(model);
            Assert.IsNotEmpty(moves);
            var clip = AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>().First(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
            string flags = $"root {clip.hasRootCurves}, motion {clip.hasMotionCurves}, float {clip.hasMotionFloatCurves}, generic {clip.hasGenericRootTransform}, speed {clip.averageSpeed}\n" + string.Join("\n", moves);
            Assert.Greater(clip.averageSpeed.magnitude, 0f, "the fixture must have root motion: " + flags);

            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(metres: true) });

            Assert.AreEqual(1f, ((ModelImporter)AssetImporter.GetAtPath(model)).fileScale, 1e-6f, Lines(result) + "\n" + flags);
            CollectionAssert.AreEqual(moves, Moves(model));
            CollectionAssert.AreEqual(clips, ClipIds(model));
        }

        [TestCase("copy")]
        [TestCase("import")]
        [TestCase("reimport")]
        [TestCase("concurrent")]
        [TestCase("vanished")]
        public void AFailedReplacementKeepsTheOriginalAndRespectsLaterSaves(string fault)
        {
            string model = Path.Combine(folder, "file.fbx"), old = Path.Combine(folder, "old.fbx"), next = Path.Combine(folder, "new.fbx");
            File.WriteAllText(old, "old");
            File.Copy(old, model);
            if (fault != "copy" && fault != "vanished") File.WriteAllText(next, "converted");
            int calls = 0;
            void Import(bool changed)
            {
                calls++;
                Assert.AreEqual(changed ? "converted" : "old", File.ReadAllText(model));
                if (fault == "concurrent") File.WriteAllText(model, "external");
                if (changed || fault == "reimport") throw new InvalidOperationException("test import failure");
            }
            var stamp = FbxPolygonSplitFile.SourceFingerprint(model);
            // As a swap that fails half way leaves it on Windows: the write did not succeed and the file is gone.
            if (fault == "vanished") File.Delete(model);
            var error = Assert.Catch(() => FbxUnits.ReplaceAndImport(model, next, old, stamp, Import));
            if (fault == "concurrent" || fault == "reimport")
            {
                Assert.IsInstanceOf<FbxUnits.RecoveryFailedException>(error);
                StringAssert.Contains(old, error.Message);
            }
            else Assert.IsInstanceOf<IOException>(error);
            Assert.AreEqual(fault == "copy" || fault == "vanished" ? 0 : fault == "concurrent" ? 1 : 2, calls);
            Assert.AreEqual(fault == "concurrent" ? "external" : "old", File.ReadAllText(model));
            Assert.AreEqual("old", File.ReadAllText(old));
            Assert.IsEmpty(Directory.GetFiles(folder, "*.tmp"));
        }

        [Test]
        public void FixConvertsTheFile_AndTheModelAndItsPrefabLookAsTheyDid()
        {
            string model = Imported(out string prefab);
            string[] look = Look(model), prefabLook = Look(prefab), moves = Moves(model), clips = ClipIds(model);
            Assert.IsNotEmpty(clips, "the source must import a real take");
            Assert.IsNotEmpty(moves, "the fixture must exercise a curve");
            Assert.IsTrue(moves.Any(m => m.Contains("Seat") && m.Contains("Position")), "the animated seat must be bound");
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
            CollectionAssert.AreEqual(clips, ClipIds(model));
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
