// FbxSceneCleanupTests.cs — the scene cleanup of a model's FBX (Prepare Fix's Scene Cleanup):
// which objects go and which stay with the reason (FbxSceneCleanup.Plan, pure), and the edit of
// the file's own records (FbxPolygonSplitFile.ApplyScene): what stays is read back as it was;
// and the guards of its write (FbxSceneCleanup.WriteSteps): another save of the file, a changed map,
// a reference made after the plan or a stop leave the model as it was, and Preview leaves out the
// fixes of the meshes Apply takes out.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using UnityEngine;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using Autodesk.Fbx;
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace SashaRX.MeshLab.Tests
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
        public void TheProjectIsAskedOnlyAboutWhatMayGo()
        {
            var graph = new FbxSceneGraph();
            var root = Add(graph, 1, "Bench", "Null", attribute: "Null");
            Add(graph, 2, "Seat", "Mesh", root, geometry: true);
            Assert.IsFalse(FbxSceneCleanup.AsksOfNodes(graph, FbxSceneFaults.All), "a dummy that holds a mesh stays whoever uses it");
            Add(graph, 3, "Cam", "Camera", root, attribute: "Camera");
            Assert.IsTrue(FbxSceneCleanup.AsksOfNodes(graph, FbxSceneFaults.All));
            Assert.IsFalse(FbxSceneCleanup.AsksOfNodes(graph, FbxSceneFaults.HiddenObjects));
        }

        [Test]
        public void WhatAnAnimationMoves_StaysAsLongAsTheAnimationDoes()
        {
            var graph = Scene(out var nodes);
            graph.animationStacks = 1;
            graph.animationCurves = 9;
            nodes["Marker"].animated = nodes["GroupCam"].animated = true;
            var defaults = PrepareRecipe.DefaultCleanup;
            var plan = FbxSceneCleanup.Plan(graph, defaults, "m.fbx");
            CollectionAssert.AreEqual(new[] { "Cam", "Lamp" }, Removed(graph, plan), "Group holds the camera that moves");
            StringAssert.Contains("an animation that stays in the file moves it", plan.kept.Single(k => k.subject == "'Marker'").message);
            CollectionAssert.AreEqual(new[] { "Cam", "Group", "GroupCam", "Lamp", "Marker" }, Removed(graph, FbxSceneCleanup.Plan(graph, defaults | FbxSceneFaults.Animation, "m.fbx")));
            CollectionAssert.AreEqual(new[] { "Cam", "Lamp" }, Removed(graph, FbxSceneCleanup.Plan(graph, defaults | FbxSceneFaults.Animation, "m.fbx", animationKeep: "a controller uses its clips")));
        }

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
            Add(graph, 20, "Lens", "Mesh", nodes["Cam"], geometry: true);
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

        // The write plans again just before the swap: what the staged edit takes out that the fresh plan keeps stops it.
        static FbxScenePlan Staged(FbxSceneGraph graph, FbxSceneFaults faults, Func<FbxSceneNode, string> keep = null,
            string animationKeep = null, Func<FbxSceneMedium, string> mediaKeep = null)
        {
            var plan = FbxSceneCleanup.Plan(graph, faults, "m.fbx", keep, animationKeep: animationKeep, mediaKeep: mediaKeep);
            plan.graph = graph;
            return plan;
        }

        [Test]
        public void AStagedEditStandsWhileTheFreshPlanTakesOutAsMuchOrMore()
        {
            var graph = Scene(out _);
            var staged = Staged(graph, FbxSceneFaults.CamerasAndLights);
            Assert.IsNull(FbxSceneCleanup.Narrowed(staged, Staged(graph, FbxSceneFaults.CamerasAndLights)));
            Assert.IsNull(FbxSceneCleanup.Narrowed(staged, Staged(graph, FbxSceneFaults.All)), "a plan that takes out more still covers the edit");
        }

        [Test]
        public void AnObjectAReferenceNowKeepsStopsTheWriteWithItsReason()
        {
            var graph = Scene(out _);
            var staged = Staged(graph, FbxSceneFaults.All);
            string late = FbxSceneCleanup.Narrowed(staged, Staged(graph, FbxSceneFaults.All, n => n.name == "Group" ? "a prefab refers to it" : null));
            StringAssert.Contains("'Group' now stays", late);
            StringAssert.Contains("a prefab refers to it", late);
        }

        [Test]
        public void TheAnimationOrAnImageNowKeptStopsTheWrite()
        {
            var graph = Scene(out _);
            graph.animationStacks = 1;
            graph.animationCurves = 3;
            graph.embedded.Add(new FbxSceneMedium { id = 50, name = "wood.png" });
            var staged = Staged(graph, FbxSceneFaults.Animation | FbxSceneFaults.EmbeddedMedia);
            Assert.IsTrue(staged.edit.animation && staged.edit.media.Contains(50));
            StringAssert.Contains("a controller uses its clips",
                FbxSceneCleanup.Narrowed(staged, Staged(graph, FbxSceneFaults.Animation | FbxSceneFaults.EmbeddedMedia, animationKeep: "a controller uses its clips")));
            string media = FbxSceneCleanup.Narrowed(staged, Staged(graph, FbxSceneFaults.Animation | FbxSceneFaults.EmbeddedMedia, mediaKeep: _ => "its map changed"));
            StringAssert.Contains("'wood.png' now stays", media);
            StringAssert.Contains("its map changed", media);
        }

        [Test]
        public void ARefusalNowStopsTheWrite()
        {
            var graph = Scene(out _);
            var fresh = Staged(graph, FbxSceneFaults.All);
            fresh.refusal = "the file is read-only";
            Assert.AreEqual("the file is read-only", FbxSceneCleanup.Narrowed(Staged(graph, FbxSceneFaults.All), fresh));
        }

        [Test]
        public void AFileOfTheMapsNameIsNoCopyUnlessItHoldsTheImagesBytes()
        {
            string folder = Path.Combine(Path.GetTempPath(), "meshlab-map-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var image = new byte[] { 137, 80, 78, 71, 1, 2, 3, 4 };
                File.WriteAllBytes(Path.Combine(folder, "wood.png"), image);
                byte[] hash;
                using (var sha = SHA256.Create()) hash = sha.ComputeHash(image);
                var unknown = new FbxSceneMedium { id = 1, name = "wood.png", contentLength = image.Length };
                Assert.IsFalse(FbxSceneCleanup.MapFound(unknown, folder), "an image whose bytes were not hashed has no copy: the name alone is no proof");
                var known = new FbxSceneMedium { id = 1, name = "wood.png", contentLength = image.Length, contentHash = hash };
                Assert.IsTrue(FbxSceneCleanup.MapFound(known, folder));
                var other = (byte[])image.Clone();
                other[5] ^= 0xFF;
                File.WriteAllBytes(Path.Combine(folder, "wood.png"), other);
                Assert.IsFalse(FbxSceneCleanup.MapFound(known, folder), "the same name and length with other bytes is no copy");
            }
            finally { Directory.Delete(folder, true); }
        }

        [Test]
        public void AMapPutBesideTheModelAfterItsSceneWasReadIsFound()
        {
            string folder = Path.Combine(Path.GetTempPath(), "meshlab-map-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var image = new byte[] { 1, 2, 3, 4 };
                string model = Path.Combine(folder, "model.fbx"), map = Path.Combine(folder, "wood.png");
                using var sha = SHA256.Create();
                var kept = Scene(out _);
                kept.animationStacks = 2;
                (kept.unit, kept.unitsRefusal) = (100d, "a camera");
                kept.embedded.Add(new FbxSceneMedium { id = 5, name = "wood.png", contentLength = image.Length, contentHash = sha.ComputeHash(image) });
                Assert.AreSame(kept, FbxSceneCleanup.WithMapsNow(kept, model), "no map then, none now");

                File.WriteAllBytes(map, image);
                var found = FbxSceneCleanup.WithMapsNow(kept, model);
                Assert.AreEqual(kept.unit, found.unit, "the file's unit goes with it");
                Assert.AreEqual(kept.unitsRefusal, found.unitsRefusal);
                Assert.AreEqual(map, found.embedded.Single().mapFile);
                Assert.AreEqual(5, found.embedded.Single().id);
                Assert.IsNull(kept.embedded.Single().mapFile, "the graph another run may be reading is left as it is");
                CollectionAssert.AreEqual(kept.nodes, found.nodes);
                Assert.AreSame(found.nodes[2], found.Node(found.nodes[2].id));
                Assert.AreEqual(2, found.animationStacks);
                Assert.AreSame(found, FbxSceneCleanup.WithMapsNow(found, model), "the map as it was compared is not compared again");

                File.WriteAllBytes(map, new byte[] { 9, 9 });
                Assert.IsNull(FbxSceneCleanup.WithMapsNow(found, model).embedded.Single().mapFile, "another image under its name");
                File.Delete(map);
                Assert.IsNull(FbxSceneCleanup.WithMapsNow(found, model).embedded.Single().mapFile);
            }
            finally { Directory.Delete(folder, true); }
        }
    }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
    public class FbxSceneCleanupFileTests
    {
        string folder;

        [SetUp]
        public void SetUp() => Directory.CreateDirectory(folder = Path.Combine(Path.GetTempPath(), "meshlab-scene-" + Guid.NewGuid().ToString("N")));

        string project;

        [TearDown]
        public void TearDown()
        {
            FbxSceneCleanup.AfterStage = null;
            FbxSceneCleanup.WhileStaging = null;
            if (project != null) AssetDatabase.DeleteAsset(project);
            project = null;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        // A quad; with lightmapU, a UV set and a lightmap UV set (UV1 in Unity) whose first corner stands at (lightmapU, 0).
        static FbxNode Quad(FbxScene scene, string name, double? lightmapU = null)
        {
            var mesh = FbxMesh.Create(scene, name);
            mesh.InitControlPoints(4);
            var points = new[] { new FbxVector4(0, 0, 0), new FbxVector4(1, 0, 0), new FbxVector4(1, 1, 0), new FbxVector4(0, 1, 0) };
            for (int i = 0; i < 4; i++) mesh.SetControlPointAt(points[i], i);
            mesh.BeginPolygon(); for (int i = 0; i < 4; i++) mesh.AddPolygon(i); mesh.EndPolygon();
            if (lightmapU is double u)
            {
                mesh.CreateLayer();
                mesh.CreateLayer();
                for (int layer = 0; layer < 2; layer++)
                {
                    var uv = FbxLayerElementUV.Create(mesh, layer == 0 ? "map1" : "lightmap");
                    uv.SetMappingMode(FbxLayerElement.EMappingMode.eByControlPoint);
                    uv.SetReferenceMode(FbxLayerElement.EReferenceMode.eDirect);
                    for (int i = 0; i < 4; i++) uv.GetDirectArray().Add(layer == 1 && i == 0 ? new FbxVector2(u, 0) : new FbxVector2(i == 1 || i == 2 ? 1 : 0, i >= 2 ? 1 : 0));
                    mesh.GetLayer(layer).SetUVs(uv, FbxLayerElement.EType.eTextureDiffuse);
                }
            }
            var node = FbxNode.Create(scene, name);
            node.SetNodeAttribute(mesh);
            return node;
        }

        // Bench (a dummy) holds Seat (a quad), Cam, Lamp, Marker (an empty dummy) and Ghost (a hidden quad); Leg (a
        // quad) stands at the top beside it. An animation take moves Seat; the material's map is embedded. With lightmapU,
        // Seat and Ghost have a lightmap UV whose first corner stands at (lightmapU, 0).
        internal static string WriteSource(string folder, string name = "source.fbx", bool embedded = true, double? lightmapU = null)
        {
            string path = Path.Combine(folder, name);
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT); manager.SetIOSettings(io);
            io.SetBoolProp(Globals.EXP_FBX_EMBEDDED, embedded);
            var scene = FbxScene.Create(manager, "Source");
            var bench = FbxNode.Create(scene, "Bench");
            bench.SetNodeAttribute(FbxNull.Create(scene, "Bench"));
            scene.GetRootNode().AddChild(bench);
            var seat = Quad(scene, "Seat", lightmapU);
            bench.AddChild(seat);
            var cam = FbxNode.Create(scene, "Cam"); cam.SetNodeAttribute(FbxCamera.Create(scene, "Cam")); bench.AddChild(cam);
            var lamp = FbxNode.Create(scene, "Lamp"); lamp.SetNodeAttribute(FbxLight.Create(scene, "Lamp")); bench.AddChild(lamp);
            var marker = FbxNode.Create(scene, "Marker"); marker.SetNodeAttribute(FbxNull.Create(scene, "Marker")); bench.AddChild(marker);
            var ghost = Quad(scene, "Ghost", lightmapU); ghost.SetVisibility(false); bench.AddChild(ghost);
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
        public void TheKeptSceneOfAnUnchangedFileFindsTheMapPutBesideItSince()
        {
            string source = WriteSource(folder), map = Path.Combine(folder, "wood.png");
            var image = File.ReadAllBytes(map);
            File.Delete(map);
            Assert.IsNull(ModelFileReads.Scene(source).embedded.Single().mapFile);
            File.WriteAllBytes(map, image);
            var found = ModelFileReads.Scene(source);
            Assert.AreEqual(map, found.embedded.Single().mapFile);
            Assert.AreSame(found, ModelFileReads.Scene(source), "kept with what was found");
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
            string model = ImportedModel();
            long seat = Id(model, "Seat"), leg = Id(model, "Leg");
            Assert.IsTrue(AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Any(t => t.name == "Cam"));

            var preview = PrepareRunner.Preview(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All) });
            Assert.AreEqual(PrepareLevel.Changed, preview.Level, Lines(preview));
            Assert.IsTrue(AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Any(t => t.name == "Cam"), "a preview changes nothing");
            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All) });
            StringAssert.Contains($"Changed 'Cam' {FbxSceneCleanup.CamerasCheck}", Lines(result));

            var names = AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Select(t => t.name).ToList();
            foreach (string gone in new[] { "Cam", "Lamp", "Marker", "Ghost" }) CollectionAssert.DoesNotContain(names, gone);
            Assert.AreEqual(seat, Id(model, "Seat"), "an object that stays keeps its ID");
            Assert.AreEqual(leg, Id(model, "Leg"));
            Assert.IsEmpty(AssetDatabase.LoadAllAssetsAtPath(model).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")));
        }

        // In a job's run the files that use the model and its meshes are read before the plan: it says what one call says.
        [Test]
        public void APreviewInTheStepsOfAJob_SaysOfAnObjectAPrefabUsesWhatOneCallSays()
        {
            string model = ImportedModel(lightmapU: -0.01);
            SaveAPrefabMovingCam(model, project + "/Holder.prefab");
            IPrepareStep[] Steps() => new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All) };

            var atOnce = PrepareRunner.Preview(PrepareTarget.ForAsset(model), Steps());
            PrepareResult inSteps = null;
            using (var run = PrepareJob.Targets(new[] { (PrepareTarget.ForAsset(model), new PrepareChain(null, "given", Steps())) }, false, r => inSteps = r))
                while (run.MoveNext()) { /* each step does its work */ }

            StringAssert.Contains("Holder.prefab", Lines(atOnce));
            StringAssert.Contains("Changed 'Seat' Lightmap UV", Lines(atOnce));
            Assert.AreEqual(Lines(atOnce), Lines(inSteps));
        }

        // The model written into a folder of its own under Assets/ and imported, the map beside it when asked; the folder
        // goes in TearDown.
        string ImportedModel(bool withMap = false, double? lightmapU = null)
        {
            string name = "MeshLabSceneCleanup_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            project = "Assets/" + name;
            string source = WriteSource(folder, lightmapU: lightmapU), model = project + "/SM_Bench.fbx";
            if (withMap)
            {
                File.Copy(Path.Combine(folder, "wood.png"), Path.GetFullPath(project + "/wood.png"));
                AssetDatabase.ImportAsset(project + "/wood.png", ImportAssetOptions.ForceSynchronousImport);
            }
            File.Copy(source, Path.GetFullPath(model));
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            return model;
        }

        static FbxScenePlan PlanOf(string model, FbxSceneFaults faults)
            => FbxSceneCleanup.PlanFor(model, FbxSceneCleanup.Read(AssetFilePath.Physical(model)), faults);

        static string Lines(FbxScenePlan plan)
            => plan.refusal + "\n" + string.Join("\n", plan.removed.Concat(plan.kept).Select(l => $"{l.subject} {l.check}: {l.message}"));

        static string Lines(PrepareResult run)
            => string.Join("\n", run.Steps.SelectMany(st => st.Report.Lines).Select(l => $"{l.level} {l.subject} {l.check}: {l.message}"));

        static void Write(string model, FbxScenePlan plan)
        {
            using var steps = FbxSceneCleanup.WriteSteps(model, plan, _ => { }, false);
            while (steps.MoveNext()) { }
        }

        static long Id(string model, string child)
        {
            var t = AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Single(c => c.name == child);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t.gameObject, out _, out long id));
            return id;
        }

        // Another save of a file: other bytes of the same length, its write time put back, which a look at its length and
        // write time alone misses.
        static byte[] SaveOverSilently(string full, Func<byte[], byte[]> change)
        {
            var written = File.GetLastWriteTimeUtc(full);
            var bytes = change(File.ReadAllBytes(full));
            File.WriteAllBytes(full, bytes);
            File.SetLastWriteTimeUtc(full, written);
            return bytes;
        }

        // A letter of the first "Bench" in the file changed: a name, the records still read.
        static byte[] Renamed(byte[] bytes)
        {
            var name = System.Text.Encoding.ASCII.GetBytes("Bench");
            for (int at = 0; at + name.Length <= bytes.Length; at++)
                if (bytes.Skip(at).Take(name.Length).SequenceEqual(name))
                {
                    var copy = (byte[])bytes.Clone();
                    copy[at] = (byte)'C';
                    return copy;
                }
            Assert.Fail("the file names no Bench");
            return bytes;
        }

        static string[] Scratch() => Directory.GetFiles(Path.GetTempPath(), "meshlab-scene-*.fbx");

        [Test]
        public void AFileSavedAgainAfterItsSceneWasReadIsNotEdited()
        {
            string source = WriteSource(folder), output = Path.Combine(folder, "clean.fbx");
            var graph = FbxSceneCleanup.Read(source);
            var plan = FbxSceneCleanup.Plan(graph, FbxSceneFaults.All, "source.fbx");
            var saved = SaveOverSilently(source, Renamed);
            Assert.AreEqual(graph.source, FbxPolygonSplitFile.SourceFingerprint(source), "its length and write time do not show the save");
            var error = Assert.Throws<IOException>(() => FbxPolygonSplitFile.ApplyScene(source, output, plan.edit, graph.contentHash));
            StringAssert.Contains("other bytes", error.Message);
            Assert.IsFalse(File.Exists(output));
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(source));
        }

        [Test]
        public void ASaveFromElsewhereAfterTheEditWasStagedIsNotOverwritten()
        {
            string model = ImportedModel(), full = AssetFilePath.Physical(model);
            var plan = PlanOf(model, FbxSceneFaults.CamerasAndLights);
            Assert.IsTrue(plan.Changes, Lines(plan));
            byte[] saved = null;
            FbxSceneCleanup.AfterStage = _ => saved = SaveOverSilently(full, Renamed);
            var error = Assert.Throws<IOException>(() => Write(model, plan));
            StringAssert.Contains("saved by something else", error.Message);
            Assert.IsNotNull(saved);
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(full), "the other save stands");
        }

        [Test]
        public void AMapChangedAfterThePlanKeepsTheEmbeddedImage()
        {
            string model = ImportedModel(withMap: true), full = AssetFilePath.Physical(model);
            string map = AssetFilePath.Physical(project + "/wood.png");
            var plan = PlanOf(model, FbxSceneFaults.EmbeddedMedia);
            Assert.AreEqual(1, plan.edit.media.Count, Lines(plan));
            var before = File.ReadAllBytes(full);
            FbxSceneCleanup.AfterStage = _ => SaveOverSilently(map, bytes => { var copy = (byte[])bytes.Clone(); copy[copy.Length - 5] ^= 0xFF; return copy; });
            var error = Assert.Throws<IOException>(() => Write(model, plan));
            StringAssert.Contains("wood.png", error.Message);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "the FBX is as it was");
            Assert.AreEqual("wood.png", FbxSceneCleanup.Read(full).embedded.Single().name, "the image stays embedded");
        }

        [Test]
        public void AMapLeftAsItWasLetsTheEmbeddedImageGo()
        {
            string model = ImportedModel(withMap: true), full = AssetFilePath.Physical(model);
            var plan = PlanOf(model, FbxSceneFaults.EmbeddedMedia);
            Assert.AreEqual(1, plan.edit.media.Count, Lines(plan));
            Write(model, plan);
            Assert.IsEmpty(FbxSceneCleanup.Read(full).embedded);
        }

        // The map read and found to hold the image, saved again before the swap: the swap sees it and the image stays.
        [Test]
        public void AMapSavedAfterItWasCheckedStopsTheSwap()
        {
            string model = ImportedModel(withMap: true), full = AssetFilePath.Physical(model);
            string map = AssetFilePath.Physical(project + "/wood.png");
            var plan = PlanOf(model, FbxSceneFaults.EmbeddedMedia);
            Assert.AreEqual(1, plan.edit.media.Count, Lines(plan));
            var (read, changed) = FbxSceneCleanup.Verify(full, plan);
            Assert.IsNull(changed);
            CollectionAssert.Contains(read.Select(f => Path.GetFileName(f.path)).ToList(), "wood.png", "the map is among the files the swap looks at");
            Assert.IsNull(FbxSceneCleanup.ChangedSince(read), "nothing saved yet");
            var bytes = File.ReadAllBytes(map);
            bytes[bytes.Length - 5] ^= 0xFF;
            File.WriteAllBytes(map, bytes);
            File.SetLastWriteTimeUtc(map, File.GetLastWriteTimeUtc(map).AddSeconds(1));
            Assert.AreEqual("wood.png", FbxSceneCleanup.ChangedSince(read));
        }

        // The plan of an Apply saved the project first; its re-plan before the swap saves nothing changed since.
        [Test]
        public void ThePlanMadeAgainBeforeTheSwapSavesNothing()
        {
            string model = ImportedModel();
            var plan = FbxSceneCleanup.PlanFor(model, FbxSceneCleanup.Read(AssetFilePath.Physical(model)), FbxSceneFaults.All, saveFirst: true);
            Assert.IsTrue(plan.Changes, Lines(plan));
            var material = new Material(Shader.Find("Hidden/InternalErrorShader"));
            AssetDatabase.CreateAsset(material, project + "/edited.mat");
            material.renderQueue = 2100;
            EditorUtility.SetDirty(material);
            Assert.IsNull(FbxSceneCleanup.StillAllowed(model, plan));
            Assert.IsTrue(EditorUtility.IsDirty(material), "an asset changed after the plan stays unsaved");
        }

        // An instance of the model in a scene of its own, Cam moved, saved as a prefab of the project: an override of an
        // object the plan takes out, made after the plan.
        static void SaveAPrefabMovingCam(string model, string prefab)
        {
            var stage = EditorSceneManager.NewPreviewScene();
            try
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(model), stage);
                instance.GetComponentsInChildren<Transform>(true).Single(t => t.name == "Cam").localPosition += Vector3.up;
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(instance, prefab));
            }
            finally { EditorSceneManager.ClosePreviewScene(stage); }
        }

        [Test]
        public void AnOverrideSavedAfterThePlanKeepsTheObjectAndItsId()
        {
            string model = ImportedModel(), full = AssetFilePath.Physical(model), prefab = project + "/Holder.prefab";
            var plan = PlanOf(model, FbxSceneFaults.CamerasAndLights);
            Assert.IsTrue(plan.edit.models.Contains(plan.graph.nodes.Single(n => n.name == "Cam").id), Lines(plan));
            long cam = Id(model, "Cam"), seat = Id(model, "Seat");
            var before = File.ReadAllBytes(full);
            FbxSceneCleanup.AfterStage = _ => SaveAPrefabMovingCam(model, prefab);
            var error = Assert.Throws<IOException>(() => Write(model, plan));
            StringAssert.Contains("'Cam' now stays", error.Message);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "nothing was written");
            Assert.AreEqual(cam, Id(model, "Cam"), "the overridden object keeps its ID");
            Assert.AreEqual(seat, Id(model, "Seat"));
            StringAssert.Contains("Holder.prefab", PlanOf(model, FbxSceneFaults.CamerasAndLights).kept.Single(k => k.subject == "'Cam'").message,
                "a plan made now keeps it for the prefab");
            var held = AssetDatabase.LoadAssetAtPath<GameObject>(prefab).GetComponentsInChildren<Transform>(true).Single(t => t.name == "Cam");
            Assert.AreEqual(Vector3.up, held.localPosition - AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Single(t => t.name == "Cam").localPosition,
                "the prefab's override still finds its object");
        }

        [Test]
        public void APlanReadsTheProjectOnceAndNotAtAllAfterAWorkerDid()
        {
            string model = ImportedModel(withMap: true);
            SaveAPrefabMovingCam(model, project + "/Holder.prefab");
            var graph = FbxSceneCleanup.Read(AssetFilePath.Physical(model));
            int before = FileIdRebind.ReferenceIndex.Listings;
            var plan = FbxSceneCleanup.PlanFor(model, graph, FbxSceneFaults.All);
            Assert.AreEqual(1, FileIdRebind.ReferenceIndex.Listings - before, "one reading for every object, image and take");
            StringAssert.Contains("Holder.prefab", plan.kept.Single(k => k.subject == "'Cam'").message);

            FileIdRebind.ProjectFiles ahead = null;
            using (var read = FbxSceneCleanup.ReadProject(model, graph, FbxSceneFaults.All, files => ahead = files))
                while (read.MoveNext()) System.Threading.Thread.Yield();
            Assert.IsNotNull(ahead);
            before = FileIdRebind.ReferenceIndex.Listings;
            var again = FbxSceneCleanup.PlanFor(model, graph, FbxSceneFaults.All, project: ahead);
            Assert.AreEqual(0, FileIdRebind.ReferenceIndex.Listings - before);
            Assert.AreEqual(Lines(plan), Lines(again));
        }

        [Test]
        public void AStoppedCleanupLeavesTheModelAndNoScratchFile()
        {
            string model = ImportedModel(), full = AssetFilePath.Physical(model);
            var plan = PlanOf(model, FbxSceneFaults.All);
            Assert.IsTrue(plan.Changes, Lines(plan));
            Assume.That(UiJob.LeftBehind, Is.EqualTo(0), "no stage of an earlier test still runs");
            var before = File.ReadAllBytes(full);
            var earlier = new HashSet<string>(Scratch());
            // The worker is held before it stages, and the stop waits until it is held: a stop that came before the pool had
            // started the work would end it unrun (UiJob.Wait hands its token to Task.Run), with nothing held and nothing left
            // behind. So the stop finds the worker running whatever the threads' timing.
            using var hold = new System.Threading.ManualResetEventSlim(false);
            using var held = new System.Threading.ManualResetEventSlim(false);
            FbxSceneCleanup.WhileStaging = _ =>
            {
                held.Set();
                hold.Wait(10000);
            };
            try
            {
                using (var steps = FbxSceneCleanup.WriteSteps(model, plan, _ => Assert.Fail("a stopped cleanup has no outcome"), true))
                {
                    Assert.IsTrue(steps.MoveNext(), "the edit is staged on a worker while the editor runs");
                    Assert.IsTrue(held.Wait(10000), "the worker started its staging before the stop");
                }
                Assert.AreEqual(1, UiJob.LeftBehind, "the stop left the held worker behind");
            }
            finally { hold.Set(); }
            // The stopped worker is left behind and ends on its own once let go, its scratch file discarded as it ends (the
            // abandon runs before the left-behind task completes).
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() =>
            {
                UiJob.WatchLeftBehind();
                return UiJob.LeftBehind == 0;
            }, 10000), "the stopped worker ended");
            CollectionAssert.IsEmpty(Scratch().Where(s => !earlier.Contains(s)), "no scratch file is left");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(full), "the model is as it was");
        }

        [Test]
        public void APreviewLeavesOutTheFixesOfMeshesApplyTakesOut()
        {
            string model = ImportedModel(lightmapU: -0.01);
            CollectionAssert.AreEquivalent(new[] { "Ghost" }, FbxSceneCleanup.MeshesTakenOut(model, PlanOf(model, FbxSceneFaults.All)));
            var preview = PrepareRunner.Preview(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All) });
            string previewed = Lines(preview);
            StringAssert.Contains("Changed 'Seat' Lightmap UV", previewed);
            StringAssert.DoesNotContain("'Ghost' Lightmap UV", previewed, "the hidden Ghost goes with the cleanup: its clamp has nothing to go into");

            List<string> handed = null;
            var applied = PrepareRunner.Apply(PrepareTarget.ForAsset(model), new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All,
                write: (path, entries, meshes) => { handed = entries.Select(e => e.fbxMesh.name).ToList(); return FbxWriteOutcome.Written; }) });
            string lines = Lines(applied);
            CollectionAssert.AreEqual(new[] { "Seat" }, handed, lines);
            StringAssert.Contains("Changed 'Seat' Lightmap UV", lines);
            StringAssert.DoesNotContain("'Ghost' Lightmap UV", lines);
        }

        // The cleanup written, the mesh fixes not: the report says the cleanup is in the file.
        string FixAfterTheCleanup(FbxWriteOutcome outcome)
        {
            string model = ImportedModel(lightmapU: -0.01);
            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(model),
                new IPrepareStep[] { new FixStep(scene: FbxSceneFaults.All, write: (path, entries, meshes) => outcome) });
            string lines = Lines(result);
            StringAssert.Contains($"Changed 'Cam' {FbxSceneCleanup.CamerasCheck}", lines);
            CollectionAssert.DoesNotContain(AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponentsInChildren<Transform>(true).Select(t => t.name).ToList(), "Cam",
                "the cleanup is in the file");
            return lines;
        }

        [Test]
        public void MeshFixesNotWrittenAfterTheCleanupSayTheCleanupStands()
            => StringAssert.Contains("the mesh fixes were not written (see the Console); the scene cleanup above is in the FBX", FixAfterTheCleanup(FbxWriteOutcome.NotWritten));

        [Test]
        public void MeshFixesAlreadyInTheFileAfterTheCleanupSayOnlyTheCleanupWasWritten()
            => StringAssert.Contains("only the scene cleanup above was written", FixAfterTheCleanup(FbxWriteOutcome.Unchanged));
    }
#endif
}
