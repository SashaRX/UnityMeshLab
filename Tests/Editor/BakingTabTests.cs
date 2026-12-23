using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // What the Baking tab says and keeps: the radius a model starts with, what a Target would overwrite, what a button came
    // to, the colour stack kept with its model and what a save takes of it.
    public sealed class BakingTabTests
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        readonly List<Object> owned = new List<Object>();
        string folder;

        [SetUp]
        public void SetUp() => folder = Path.Combine(Path.GetTempPath(), "MeshLabStacks_" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static void Set(object target, string name, object value) => target.GetType().GetField(name, Private).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Private).GetValue(target);
        static void Call(object target, string name, params object[] with) => target.GetType().GetMethod(name, Private).Invoke(target, with);

        // ── AO ──

        [Test]
        public void TheRadiusFollowsTheSizeOfTheModel()
        {
            Assert.AreEqual(.35f, VertexColorBakingTool.RadiusFor(Vector3.one, false), 1e-4f, "A fifth of the diagonal, in two digits");
            Assert.AreEqual(VertexColorBakingTool.MaxAutoRadius, VertexColorBakingTool.RadiusFor(Vector3.one * 100f, false), 1e-4f);
            Assert.AreEqual(.2f, VertexColorBakingTool.RadiusFor(new Vector3(3f, .2f, 5f), true), 1e-4f, "Thickness: the shortest side");
            Assert.Greater(VertexColorBakingTool.RadiusFor(new Vector3(3f, 0f, 5f), true), .5f, "A flat model has no thickness to follow");
            Assert.AreEqual(VertexColorBakingTool.MinRadius, VertexColorBakingTool.RadiusFor(Vector3.zero, false), 1e-6f);
        }

        [Test]
        public void ATargetSaysWhatItWouldOverwrite()
        {
            // Vertex colours, UV0 and UV1.
            const int Carried = 1 | 2 | 4;
            StringAssert.Contains("G is replaced", VertexColorBakingTool.TargetTaken(0, 1, Carried));
            StringAssert.Contains("texture UVs", VertexColorBakingTool.TargetTaken(1, 0, Carried));
            StringAssert.Contains("lightmap UVs", VertexColorBakingTool.TargetTaken(2, 0, Carried));
            Assert.IsNull(VertexColorBakingTool.TargetTaken(3, 0, Carried), "Nothing in UV2");
            StringAssert.Contains("UV2", VertexColorBakingTool.TargetTaken(3, 0, 8));
            Assert.IsNull(VertexColorBakingTool.TargetTaken(0, 0, 0));
        }

        [Test]
        public void AnApplySaysThatTheFileDidNotChange()
        {
            var fbx = VertexColorBakingTool.AppliedOutcome(3, 3);
            Assert.AreEqual(UiState.Warning, fbx.state);
            StringAssert.Contains("3 meshes", fbx.text);
            StringAssert.Contains("Overwrite FBX", fbx.text);
            Assert.AreEqual(UiState.Ok, VertexColorBakingTool.AppliedOutcome(1, 0).state, "A mesh of the scene is saved with it");
        }

        [Test]
        public void TheFooterSaysWhatASaveWritesAndWhyItIsOff()
        {
            var tool = new VertexColorBakingTool();
            Set(tool, "ctx", new UvToolContext());
            Assert.AreEqual("Nothing baked yet.", tool.SaveBlockedBy);
            Assert.IsNull(tool.Unsaved);
            Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            StringAssert.StartsWith("Change the stack first", tool.SaveBlockedBy);
            Set(tool, "layerInUse", true);
            StringAssert.StartsWith("Wait for the stack", tool.SaveBlockedBy);
            Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.TextureAO);
            StringAssert.Contains("Save AO TGA", tool.SaveBlockedBy);
            StringAssert.Contains("nothing goes into the FBX", tool.SaveNote);
        }

        [Test]
        public void ASaveIntoTheModelsFilesEndsTheUnsavedWork()
        {
            var tool = new VertexColorBakingTool();
            Set(tool, "ctx", new UvToolContext());
            Set(tool, "aoUnsaved", true);
            var one = new[] { "Assets/Crate.fbx" };
            Call(tool, "SaveEnded", VertexColorBakingTool.BakeKind.AO, new string[0], 1, true);
            Assert.IsNotNull(tool.Unsaved, "Cancelled: nothing was written");
            Call(tool, "SaveEnded", VertexColorBakingTool.BakeKind.AO, one, 2, true);
            Assert.IsNotNull(tool.Unsaved, "One of two files");
            Call(tool, "SaveEnded", VertexColorBakingTool.BakeKind.AO, one, 1, true);
            Assert.IsNull(tool.Unsaved);
            var said = Get<(UiState state, string text)?>(tool, "applyOutcome");
            Assert.AreEqual((UiState.Ok, "Saved into Crate.fbx."), said.Value);
        }

        // ── Textures ──

        [Test]
        public void ATextureBakeSaysWhatIsWrongAndWhatToDo()
        {
            Assert.AreEqual(UiState.Ok, TextureAoBakePanel.Outcome(1, 0, "GPU", false, null).state);
            var missed = TextureAoBakePanel.Outcome(2, 130, "GPU", false, null);
            Assert.AreEqual(UiState.Warning, missed.state);
            StringAssert.Contains("2 textures", missed.text);
            StringAssert.Contains("raise Projection", missed.text);
            StringAssert.Contains("Occlusion slot", TextureAoBakePanel.NextStep(false, 0));
            StringAssert.Contains("UV1", TextureAoBakePanel.NextStep(false, 1));
        }

        [Test]
        public void ATexturePanelKeepsItsSettingsAndItsKindOfBake()
        {
            var panel = new TextureAoBakePanel();
            var settings = Get<RemeshSettings>(panel, "settings");
            settings.textureResolution = 1024;
            settings.sourceAO.samples = 256;
            Set(panel, "uvChannel", 1);
            string kept = panel.SaveSettings();

            var lit = new TextureAoBakePanel(lighting: true);
            lit.RestoreSettings(kept);
            var restored = Get<RemeshSettings>(lit, "settings");
            Assert.AreEqual(1024, restored.textureResolution);
            Assert.AreEqual(256, restored.sourceAO.samples);
            Assert.AreEqual(1, Get<int>(lit, "uvChannel"));
            Assert.AreEqual(RemeshBakeMode.Beauty, restored.bakeMode, "Which bake it is belongs to the panel");
            Assert.IsFalse(restored.bakeSourceAO);

            lit.RestoreSettings("");
            Assert.AreEqual(1024, Get<RemeshSettings>(lit, "settings").textureResolution);
        }

        // ── Colours ──

        [Test]
        public void AStackAndItsVariantsComeBackAsTheyWereKept()
        {
            var kept = new VertexColorKeptStack { model = "Crate", stack = VertexColorStack.Solid(Color.red) };
            kept.stack.layers.Add(new VertexColorLayer { name = "Stripes", source = VertexColorSourceKind.Ramp, opacity = .5f });
            kept.stack.layers[1].masks.Add(new VertexColorMaskTerm());
            kept.variants.Add(new VertexColorKeptVariant { suffix = "Blue", color = Color.blue, stack = VertexColorStack.Solid(Color.blue) });
            Assert.IsTrue(VertexColorStackStore.Save(folder, "crate", kept));

            var read = VertexColorStackStore.Load(folder, "crate");
            Assert.AreEqual(JsonUtility.ToJson(kept), JsonUtility.ToJson(read));
            Assert.IsNull(VertexColorStackStore.Load(folder, "barrel"));
            Assert.IsNull(VertexColorStackStore.Load(folder, null));
            Assert.IsFalse(VertexColorStackStore.Save(folder, null, kept), "A model with no name to be kept under");
        }

        [Test]
        public void AFileThatCannotBeReadIsSetAsideNotOverwritten()
        {
            Directory.CreateDirectory(folder);
            string path = VertexColorStackStore.PathFor(folder, "crate");
            File.WriteAllText(path, "{ not a stack");
            Assert.IsNull(VertexColorStackStore.Load(folder, "crate"));
            Assert.IsFalse(File.Exists(path));
            Assert.AreEqual("{ not a stack", File.ReadAllText(path + ".unread"));
        }

        [Test]
        public void TheStartStackLeavesTheColoursOfAModelAsTheyAre()
        {
            var stack = VertexColorStack.Solid(Color.white);
            Assert.IsTrue(VertexColorBakingTool.IsStartStack(stack));
            VertexColorBakingTool.StartOverExisting(stack);
            Assert.IsFalse(VertexColorBakingTool.IsStartStack(stack));

            var carried = new[] { new Color(.2f, .4f, .6f, 1f), Color.black, Color.red };
            var meshes = new[] { VertexPaintMesh.Read(Triangle(carried), Matrix4x4.identity, 0, 0) };
            var colours = VertexColorStackEval.Evaluate(stack, new VertexPaintModel(meshes));
            for (int i = 0; i < carried.Length; i++)
                for (int c = 0; c < 4; c++) Assert.AreEqual(carried[i][c], colours[0][i][c], 1f / 255f);
            Assert.IsNull(VertexColorBakingTool.ChangeOf(meshes, colours, true), "Nothing of them changes");

            stack.layers[0].color = new Color(.5f, .5f, 1f, 1f);
            colours = VertexColorStackEval.Evaluate(stack, new VertexPaintModel(meshes));
            Assert.AreEqual("R and G will be changed.", VertexColorBakingTool.ChangeOf(meshes, colours, true));
            var plain = VertexColorStackEval.Evaluate(VertexColorStack.Solid(Color.white), new VertexPaintModel(meshes));
            Assert.AreEqual("R, G and B will be replaced.", VertexColorBakingTool.ChangeOf(meshes, plain, false));
        }

        [Test]
        public void StripesStartWithMoreThanOneAndOnceIsOnce()
        {
            var field = new VertexColorField();
            Assert.IsNull(VertexColorBakingTool.ShapeSummary(field));
            VertexColorBakingTool.ChoosePattern(field, VertexColorWrap.Repeat);
            Assert.AreEqual(4f, field.repeat);
            Assert.AreEqual("4 stripes", VertexColorBakingTool.ShapeSummary(field));
            field.repeat = 7f;
            VertexColorBakingTool.ChoosePattern(field, VertexColorWrap.PingPong);
            Assert.AreEqual(7f, field.repeat, "The number the user set stays");
            Assert.AreEqual("7 mirrored stripes", VertexColorBakingTool.ShapeSummary(field));
            VertexColorBakingTool.ChoosePattern(field, VertexColorWrap.Clamp);
            Assert.AreEqual(1f, field.repeat);
        }

        [Test]
        public void AFieldOfFacingStartsWithTheSidesLeftOut()
        {
            var field = new VertexColorField { cut = VertexColorCut.Step };
            VertexColorBakingTool.ChooseField(field, VertexColorFieldKind.Facing);
            Assert.AreEqual(VertexColorFieldKind.Facing, field.kind);
            Assert.Greater(field.edge, .5f, "A side stands along the direction: half");
            VertexColorBakingTool.ChooseField(field, VertexColorFieldKind.Noise);
            Assert.AreEqual(.5f, field.edge);
            field.edge = .3f;
            VertexColorBakingTool.ChooseField(field, VertexColorFieldKind.Facing);
            Assert.AreEqual(.3f, field.edge, "An edge the user set stays");
        }
        // The colours the preview shows are what a save writes, applied or not; a stack nobody touched is not saved.
        [Test]
        public void AStackInUseIsSavedAsItIsShown()
        {
            var tool = Painted(out var entry);
            var clones = new List<Mesh>();
            try
            {
                Assert.IsEmpty(tool.SaveEntries(clones), "The stack is not in use");
                Set(tool, "layerInUse", true);
                var saved = tool.SaveEntries(clones).Single();
                Assert.That(saved.originalMesh.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)));
                Assert.IsEmpty(entry.originalMesh.colors32, "The model's own mesh is not painted");
                Set(tool, "layerDirty", true);
                Assert.IsEmpty(tool.SaveEntries(clones), "An edit is still being worked out");
            }
            finally
            {
                Call(tool, "ForgetLayers");
                foreach (var clone in clones) Object.DestroyImmediate(clone);
            }
        }

        [Test]
        public void AVariantOpenedIsEditedItselfAndTheModelsStackComesBack()
        {
            var tool = Painted(out _);
            try
            {
                var model = Get<VertexColorStack>(tool, "layerStack");
                var variants = Get<List<VariantExportPipeline.Variant>>(tool, "layerVariants");
                foreach (string name in new[] { "Red", "Blue" })
                    variants.Add(new VariantExportPipeline.Variant { suffix = name, stack = VertexColorStack.Solid(Color.white) });

                Call(tool, "OpenVariant", 1);
                Assert.AreSame(variants[1].stack, Get<VertexColorStack>(tool, "layerStack"), "The variant's own stack, not a copy");
                Assert.IsTrue(Get<bool>(tool, "layerInUse"), "It is shown on the model");
                Call(tool, "RemoveVariant", 0);
                Assert.AreEqual(0, Get<int>(tool, "editedVariant"), "Blue is open and first now");

                Call(tool, "OpenVariant", -1);
                Assert.AreSame(model, Get<VertexColorStack>(tool, "layerStack"));
                Assert.IsFalse(Get<bool>(tool, "layerInUse"), "The model's stack was not in use before");
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        [Test]
        public void VariantNamesThatCannotBeFilesAreSaid()
        {
            static VariantExportPipeline.Variant Named(string name) => new VariantExportPipeline.Variant { suffix = name };
            Assert.IsNull(VertexColorBakingTool.VariantProblem(new[] { Named("Red"), Named("Dark_Red2") }));
            StringAssert.Contains("letters, digits and underscore", VertexColorBakingTool.VariantProblem(new[] { Named("Dark-Red") }));
            StringAssert.Contains("Two variants are called 'red'", VertexColorBakingTool.VariantProblem(new[] { Named("Red"), Named("red") }));
            StringAssert.Contains("no name", VertexColorBakingTool.VariantProblem(new[] { Named("") }));
            Assert.AreEqual("Variant3", VertexColorBakingTool.FreeSuffix(new[] { Named("Variant1"), Named("variant2"), Named("Variant4") }));
        }

        [Test]
        public void AVariantIsMadeFromOneFbxFile()
        {
            Assert.AreEqual("Assets/Crate.fbx", VertexColorBakingTool.VariantSource(new[] { "", "Assets/Crate.fbx", "Assets/crate.FBX" }, out string problem));
            Assert.IsNull(problem);
            Assert.IsNull(VertexColorBakingTool.VariantSource(new[] { "Assets/Crate.fbx", "Assets/Barrel.fbx" }, out problem));
            StringAssert.Contains("one FBX file", problem);
            Assert.IsNull(VertexColorBakingTool.VariantSource(new string[] { null }, out problem));
            Assert.IsNotNull(problem);
            Assert.AreEqual("Assets/Props/Crate_Red.fbx", VariantExportPipeline.OutputFbxPath("Assets/Props/Crate.fbx", "Red"));
        }

        [Test]
        public void AnExportOfVariantsSaysWhatItSaved()
        {
            var red = new VariantExportPipeline.Result { ok = true, suffix = "Red", fbxPath = "Assets/Crate_Red.fbx" };
            var blue = new VariantExportPipeline.Result { suffix = "Blue", error = "no meshes" };
            var done = VertexColorBakingTool.VariantsOutcome(new[] { red }, 1, UiJobOutcome.Done, null);
            Assert.AreEqual((UiState.Ok, "Saved 1 of 1: Crate_Red.fbx."), done);
            var failed = VertexColorBakingTool.VariantsOutcome(new[] { red, blue }, 2, UiJobOutcome.Done, null);
            Assert.AreEqual(UiState.Error, failed.state);
            StringAssert.Contains("Blue: no meshes", failed.text);
            Assert.AreEqual(UiState.Skipped, VertexColorBakingTool.VariantsOutcome(new[] { red }, 2, UiJobOutcome.Cancelled, null).state);
        }

        Mesh Triangle(Color[] colours = null)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 2, 1 } };
            if (colours != null) mesh.colors = colours;
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        // The tab on Colours with one mesh and a red stack worked out for it, not in use yet.
        VertexColorBakingTool Painted(out MeshEntry entry)
        {
            var go = new GameObject("Painted");
            owned.Add(go);
            var mesh = Triangle();
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            entry = new MeshEntry { originalMesh = mesh, fbxMesh = mesh, meshFilter = filter, renderer = go.AddComponent<MeshRenderer>(), include = true };
            var context = new UvToolContext();
            context.MeshEntries.Add(entry);
            var tool = new VertexColorBakingTool { layerStackFolder = folder };
            Set(tool, "ctx", context);
            Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
            var stack = VertexColorStack.Solid(Color.red);
            Set(tool, "layerStack", stack);
            tool.CheckLayerTargetsNow();
            var model = tool.ReadLayerModel();
            Set(tool, "layerModel", model);
            Set(tool, "layerColors", VertexColorStackEval.Evaluate(stack, model));
            Set(tool, "layerDirty", false);
            return tool;
        }
    }
}
