// FbxSceneCleanupTests.cs — the scene cleanup of a model's FBX (Prepare Fix's Scene Cleanup):
// which objects go and which stay with the reason (FbxSceneCleanup.Plan, pure), and the edit of
// the file's own records (FbxPolygonSplitFile.ApplyScene): what stays is read back as it was.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using Autodesk.Fbx;
using UnityEditor;
#endif

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxSceneCleanupPlanTests
    {
        static FbxSceneNode Add(FbxSceneGraph graph, long id, string name, string type, FbxSceneNode parent = null, string attribute = null, bool geometry = false, bool hidden = false)
        {
            var node = graph.Add(new FbxSceneNode { id = id, name = name, type = type, attribute = attribute, geometry = geometry, hidden = hidden, parent = parent?.id ?? 0 });
            parent?.children.Add(id);
            return node;
        }

        // Bench (a dummy) holds Seat (a mesh), Cam (a camera), Lamp (a light), Marker (an empty dummy) and Group (a
        // dummy holding only a camera); Ghost (a hidden mesh) and Root2 (a mesh) stand at the top beside it.
        static FbxSceneGraph Scene(out Dictionary<string, FbxSceneNode> nodes)
        {
            var graph = new FbxSceneGraph();
            var bench = Add(graph, 1, "Bench", "Null", attribute: "Null");
            nodes = new Dictionary<string, FbxSceneNode>
            {
                ["Bench"] = bench,
                ["Seat"] = Add(graph, 2, "Seat", "Mesh", bench, geometry: true),
                ["Cam"] = Add(graph, 3, "Cam", "Camera", bench, attribute: "Camera"),
                ["Lamp"] = Add(graph, 4, "Lamp", "Light", bench, attribute: "Light"),
                ["Marker"] = Add(graph, 5, "Marker", "Null", bench, attribute: "Null"),
            };
            nodes["Group"] = Add(graph, 6, "Group", "Null", bench);
            nodes["GroupCam"] = Add(graph, 7, "GroupCam", "Camera", nodes["Group"], attribute: "Camera");
            nodes["Ghost"] = Add(graph, 8, "Ghost", "Mesh", geometry: true, hidden: true);
            nodes["Root2"] = Add(graph, 9, "Root2", "Mesh", geometry: true);
            return graph;
        }

        static string[] Removed(FbxSceneGraph graph, FbxScenePlan plan)
            => graph.nodes.Where(n => plan.edit.models.Contains(n.id)).Select(n => n.name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        [Test]
        public void TakesOutCamerasLightsHiddenObjectsAndEmptyDummies()
        {
            var graph = Scene(out _);
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx");
            CollectionAssert.AreEqual(new[] { "Cam", "Ghost", "Group", "GroupCam", "Lamp", "Marker" }, Removed(graph, plan));
            Assert.IsTrue(plan.removed.Any(r => r.subject == "'Group'" && r.message.Contains("with the 1 object under it")), string.Join("\n", plan.removed));
            Assert.IsFalse(plan.removed.Any(r => r.subject == "'GroupCam'"), "an object goes with the one above it, in one line");
        }

        [Test]
        public void TakesOutOnlyTheChosenFaults()
        {
            var graph = Scene(out _);
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.CamerasAndLights, "m.fbx");
            CollectionAssert.AreEqual(new[] { "Cam", "GroupCam", "Lamp" }, Removed(graph, plan), "Group stays: empty dummies are not asked for");
            Assert.IsFalse(FbxSceneCleanup.Plan(graph, FbxSceneFaults.None, "m.fbx").edit.Changes);
        }

        [Test]
        public void AnObjectWithWhatStaysUnderItStaysWithTheReason()
        {
            var graph = Scene(out var nodes);
            nodes["Cam"].children.Add(Add(graph, 20, "Lens", "Mesh", nodes["Cam"], geometry: true).id);
            var ghostChild = Add(graph, 21, "Shown", "Mesh", nodes["Ghost"], geometry: true);
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx");
            CollectionAssert.DoesNotContain(Removed(graph, plan), "Cam");
            CollectionAssert.DoesNotContain(Removed(graph, plan), "Ghost");
            CollectionAssert.DoesNotContain(Removed(graph, plan), ghostChild.name);
            StringAssert.Contains("objects that stay are under it", plan.kept.Single(k => k.subject == "'Cam'").message);
            StringAssert.Contains("shown are under it", plan.kept.Single(k => k.subject == "'Ghost'").message);
            Assert.IsFalse(plan.kept.Any(k => k.subject == "'Bench'"), "a dummy holding what stays is no empty dummy");
        }

        [Test]
        public void BonesAndUsedObjectsStay()
        {
            var graph = Scene(out var nodes);
            nodes["Marker"].bound = true;
            nodes["Lamp"].users.Add(nodes["Seat"].id);
            nodes["Cam"].usedElsewhere = true;
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx");
            CollectionAssert.AreEqual(new[] { "Ghost", "Group", "GroupCam" }, Removed(graph, plan));
            StringAssert.Contains("skin is bound", plan.kept.Single(k => k.subject == "'Marker'").message);
            StringAssert.Contains("uses it", plan.kept.Single(k => k.subject == "'Lamp'").message);
            StringAssert.Contains("another object of the file", plan.kept.Single(k => k.subject == "'Cam'").message);
        }

        [Test]
        public void AnObjectTheProjectUsesStaysAndWhatIsUnderItIsAskedAgain()
        {
            var graph = Scene(out _);
            var asked = new List<string>();
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx", node =>
            {
                asked.Add(node.name);
                return node.name == "Group" ? "a prefab refers to it" : null;
            });
            CollectionAssert.AreEqual(new[] { "Cam", "Ghost", "GroupCam", "Lamp", "Marker" }, Removed(graph, plan));
            StringAssert.Contains("a prefab refers to it", plan.kept.Single(k => k.subject == "'Group'").message);
            CollectionAssert.Contains(asked, "GroupCam", "once Group stays, the camera under it is asked by itself");
        }

        [Test]
        public void NeverLeavesOneObjectAtTheTopWhereUnityWouldMakeItTheRoot()
        {
            var graph = new FbxSceneGraph();
            Add(graph, 1, "Body", "Mesh", geometry: true);
            Add(graph, 2, "Cam", "Camera", attribute: "Camera");
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx");
            Assert.IsFalse(plan.edit.Changes);
            StringAssert.Contains("model's root", plan.kept.Single().message);
            Assert.IsTrue(FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx", topCollapses: false).edit.models.Contains(2),
                "with the hierarchy preserved, the root stays the model's own");
        }

        [Test]
        public void NeverEmptiesTheFile()
        {
            var graph = new FbxSceneGraph();
            Add(graph, 1, "Cam", "Camera", attribute: "Camera");
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "m.fbx", topCollapses: false);
            Assert.IsFalse(plan.edit.Changes);
            StringAssert.Contains("nothing would be left", plan.kept.Single().message);
        }

        [Test]
        public void TakesOutAnimationAndEmbeddedMediaUnlessKept()
        {
            var graph = Scene(out _);
            graph.animationStacks = 2;
            graph.animationCurves = 9;
            graph.embedded.Add(new FbxSceneMedium { id = 50, name = "wood.png" });
            graph.embedded.Add(new FbxSceneMedium { id = 51, name = "only.png" });
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.Animation | FbxSceneFaults.EmbeddedMedia, "m.fbx",
                mediaKeep: m => m.name == "only.png" ? "its only copy" : null);
            Assert.IsTrue(plan.edit.animation);
            CollectionAssert.AreEquivalent(new long[] { 50 }, plan.edit.media);
            StringAssert.Contains("its only copy", plan.kept.Single(k => k.subject == "'only.png'").message);
            Assert.IsEmpty(plan.edit.models);
            StringAssert.Contains("2 animation takes removed (9 curves)", plan.removed.Single(r => r.check == FbxSceneCleanup.AnimationCheck).message);
            Assert.AreEqual("'wood.png'", plan.removed.Single(r => r.check == FbxSceneCleanup.MediaCheck).subject);
            var kept = FbxSceneCleanup.Plan(graph, FbxSceneFaults.Animation, "m.fbx", animationKeep: "a controller uses its clips");
            Assert.IsFalse(kept.edit.animation);
            StringAssert.Contains("a controller uses its clips", kept.kept.Single().message);
        }

        [Test]
        public void ADummyWithAGeometryOrAnotherAttributeIsNoEmptyDummy()
        {
            var graph = Scene(out var nodes);
            nodes["Marker"].attribute = "Skeleton";
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.EmptyDummies, "m.fbx");
            CollectionAssert.DoesNotContain(Removed(graph, plan), "Marker");
        }
    }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
    public class FbxSceneCleanupFileTests
    {
        string folder;

        [SetUp]
        public void SetUp() => Directory.CreateDirectory(folder = Path.Combine(Path.GetTempPath(), "meshlab-scene-" + Guid.NewGuid().ToString("N")));

        [TearDown]
        public void TearDown() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        static FbxNode Quad(FbxScene scene, string name)
        {
            var mesh = FbxMesh.Create(scene, name);
            mesh.InitControlPoints(4);
            var points = new[] { new FbxVector4(0, 0, 0), new FbxVector4(1, 0, 0), new FbxVector4(1, 1, 0), new FbxVector4(0, 1, 0) };
            for (int i = 0; i < 4; i++) mesh.SetControlPointAt(points[i], i);
            mesh.BeginPolygon(); for (int i = 0; i < 4; i++) mesh.AddPolygon(i); mesh.EndPolygon();
            var node = FbxNode.Create(scene, name);
            node.SetNodeAttribute(mesh);
            return node;
        }

        // Bench (a dummy) holds Seat (a quad), Cam, Lamp, Marker (an empty dummy) and Ghost (a hidden quad); Leg (a
        // quad) stands at the top beside it. An animation take moves Seat; the material's map is embedded.
        internal static string WriteSource(string folder, string name = "source.fbx", bool embedded = true)
        {
            string path = Path.Combine(folder, name);
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT); manager.SetIOSettings(io);
            io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, embedded);
            var scene = FbxScene.Create(manager, "Source");
            var bench = FbxNode.Create(scene, "Bench");
            bench.SetNodeAttribute(FbxNull.Create(scene, "Bench"));
            scene.GetRootNode().AddChild(bench);
            var seat = Quad(scene, "Seat");
            bench.AddChild(seat);
            var cam = FbxNode.Create(scene, "Cam"); cam.SetNodeAttribute(FbxCamera.Create(scene, "Cam")); bench.AddChild(cam);
            var lamp = FbxNode.Create(scene, "Lamp"); lamp.SetNodeAttribute(FbxLight.Create(scene, "Lamp")); bench.AddChild(lamp);
            var marker = FbxNode.Create(scene, "Marker"); marker.SetNodeAttribute(FbxNull.Create(scene, "Marker")); bench.AddChild(marker);
            var ghost = Quad(scene, "Ghost"); ghost.SetVisibility(false); bench.AddChild(ghost);
            scene.GetRootNode().AddChild(Quad(scene, "Leg"));

            var texture = new Texture2D(2, 2);
            try { File.WriteAllBytes(Path.Combine(folder, "wood.png"), texture.EncodeToPNG()); }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
            seat.AddMaterial(FbxStructureEdit.NewMaterial(scene, "M_Seat", 1, 1, 1, "T_Seat", Path.Combine(folder, "wood.png"), "wood.png", null));

            var stack = FbxAnimStack.Create(scene, "Take");
            var layer = FbxAnimLayer.Create(scene, "Base");
            stack.AddMember(layer);
            scene.SetCurrentAnimationStack(stack);
            seat.LclTranslation.GetCurveNode(layer, true);
            var curve = seat.LclTranslation.GetCurve(layer, "X", true);
            curve.KeyModifyBegin();
            curve.KeySet(curve.KeyAdd(FbxTime.FromSecondDouble(0)), FbxTime.FromSecondDouble(0), 0f);
            curve.KeySet(curve.KeyAdd(FbxTime.FromSecondDouble(1)), FbxTime.FromSecondDouble(1), 5f);
            curve.KeyModifyEnd();

            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.SetFileExportVersion("FBX201400") && exporter.Export(scene));
            return path;
        }

        [Test]
        public void ReadsTheSceneOfTheFile()
        {
            var graph = FbxSceneCleanup.Read(WriteSource(folder));
            FbxSceneNode Named(string name) => graph.nodes.Single(n => n.name == name);
            Assert.IsTrue(Named("Cam").IsCameraOrLight);
            Assert.IsTrue(Named("Lamp").IsCameraOrLight);
            Assert.IsTrue(Named("Marker").IsDummy);
            Assert.IsTrue(Named("Ghost").hidden);
            Assert.IsFalse(Named("Seat").hidden);
            Assert.IsTrue(Named("Seat").geometry);
            Assert.AreEqual(Named("Bench").id, Named("Seat").parent);
            Assert.AreEqual(0, Named("Leg").parent);
            Assert.AreEqual(1, graph.animationStacks);
            Assert.GreaterOrEqual(graph.animationCurves, 1);
            Assert.AreEqual("wood.png", graph.embedded.Single().name);
            Assert.IsTrue(FbxSceneCleanup.MapFound(graph.embedded.Single(), folder), "the map stands where the FBX names it");
        }

        [Test]
        public void TheCleanedFileKeepsWhatStaysAsItWas()
        {
            string source = WriteSource(folder), output = Path.Combine(folder, "clean.fbx");
            var graph = FbxSceneCleanup.Read(source);
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "source.fbx");
            CollectionAssert.AreEquivalent(new[] { "Cam", "Lamp", "Marker", "Ghost" },
                graph.nodes.Where(n => plan.edit.models.Contains(n.id)).Select(n => n.name));
            FbxPolygonSplitFile.ApplyScene(source, output, plan.edit);

            var cleaned = FbxSceneCleanup.Read(output);
            CollectionAssert.AreEquivalent(new[] { "Bench", "Seat", "Leg" }, cleaned.nodes.Select(n => n.name));
            Assert.AreEqual(0, cleaned.animationStacks);
            Assert.AreEqual(0, cleaned.animationCurves);
            Assert.IsEmpty(cleaned.embedded);
            Assert.Less(new FileInfo(output).Length, new FileInfo(source).Length);
            // The FBX SDK reads it: the quads stay quads, the map keeps its name.
            using var document = FbxSourceDocument.Load(output);
            CollectionAssert.AreEquivalent(new[] { "Seat", "Leg" }, document.Meshes.Select(m => m.GetNode(0).GetName()));
            foreach (var mesh in document.Meshes) Assert.AreEqual(4, mesh.GetPolygonSize(0));
            Assert.IsFalse(document.EmbedsMedia);
            StringAssert.Contains("wood.png", string.Join("|", document.MediaReferences.Select(r => r.filename + r.relative)));
        }

        [Test]
        public void AnEmbeddedMapFoundNowhereElseIsLeftEmbedded()
        {
            string source = WriteSource(folder);
            File.Delete(Path.Combine(folder, "wood.png"));
            var graph = FbxSceneCleanup.Read(source);
            var medium = graph.embedded.Single();
            Assert.IsFalse(FbxSceneCleanup.MapFound(medium, Path.Combine(folder, "elsewhere")));
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.EmbeddedMedia, "source.fbx",
                mediaKeep: m => FbxSceneCleanup.MapFound(m, Path.Combine(folder, "elsewhere")) ? null : "its only copy");
            Assert.IsEmpty(plan.edit.media);
            Assert.IsFalse(plan.edit.Changes);
        }

        [Test]
        public void AMapOfTheSameNameWithOtherPixelsIsNoCopy()
        {
            string source = WriteSource(folder);
            Assert.IsNotNull(FbxSceneCleanup.Read(source).embedded.Single().mapFile, "the map beside it holds the embedded bytes");
            File.WriteAllBytes(Path.Combine(folder, "wood.png"), new byte[] { 1, 2, 3, 4 });
            var medium = FbxSceneCleanup.Read(source).embedded.Single();
            Assert.IsNull(medium.mapFile);
            Assert.IsFalse(FbxSceneCleanup.MapFound(medium, folder));
        }

        [Test]
        public void ANoChangeEditCopiesTheFileByteForByte()
        {
            string source = WriteSource(folder), output = Path.Combine(folder, "same.fbx");
            FbxPolygonSplitFile.ApplyScene(source, output, new FbxSceneEdit());
            CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(output));
        }

        [Test]
        public void AnAsciiFileIsNotRead()
        {
            string path = Path.Combine(folder, "ascii.fbx");
            File.WriteAllText(path, "; FBX 7.4.0 project file\n");
            Assert.IsNull(FbxSceneCleanup.Read(path));
            StringAssert.Contains("ASCII", FbxSceneCleanup.PlanFor("Assets/ascii.fbx", null, FbxSceneFaults.All).refusal);
        }

        [Test]
        public void PrepareFixCleansTheModelsSceneAndKeepsItsObjectsIds()
        {
            string name = "MeshLabSceneCleanup_" + Guid.NewGuid().ToString("N"), assets = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            try
            {
                string model = assets + "/SM_Bench.fbx";
                File.Copy(WriteSource(folder), Path.GetFullPath(model));
                AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
                var before = AssetDatabase.LoadAssetAtPath<GameObject>(model);
                long Id(GameObject root, string child)
                {
                    var t = root.GetComponentsInChildren<Transform>(true).Single(c => c.name == child);
                    Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t.gameObject, out _, out long id));
                    return id;
                }
                long seat = Id(before, "Seat"), leg = Id(before, "Leg");
                Assert.IsTrue(before.GetComponentsInChildren<Transform>(true).Any(t => t.name == "Cam"));

                string Lines(PrepareResult run) => string.Join("\n", run.Steps.SelectMany(st => st.Report.Lines).Select(l => $"{l.level} {l.subject} {l.check}: {l.message}"));
                var preview = PrepareRunner.Preview(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All) });
                Assert.AreEqual(PrepareLevel.Changed, preview.Level, Lines(preview));
                Assert.IsTrue(AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Any(t => t.name == "Cam"), "a preview changes nothing");
                var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All) });
                StringAssert.Contains($"Changed 'Cam' {FbxSceneCleanup.CamerasCheck}", Lines(result));

                var after = AssetDatabase.LoadAssetAtPath<GameObject>(model);
                var names = after.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToList();
                foreach (string gone in new[] { "Cam", "Lamp", "Marker", "Ghost" }) CollectionAssert.DoesNotContain(names, gone);
                Assert.AreEqual(seat, Id(after, "Seat"), "an object that stays keeps its ID");
                Assert.AreEqual(leg, Id(after, "Leg"));
                Assert.IsEmpty(AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")));
            }
            finally { AssetDatabase.DeleteAsset(assets); }
        }
    }
#endif
}
