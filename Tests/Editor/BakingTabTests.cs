using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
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
            FbxOverwritePrompt.Answer = null;
            VertexColorStackStore.FinishColours();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static void Set(object target, string name, object value) => target.GetType().GetField(name, Private).SetValue(target, value);
        static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, Private).GetValue(target);
        static void Call(object target, string name, params object[] with) => target.GetType().GetMethod(name, Private).Invoke(target, with);

        // A button that runs over the meshes, to the end of its job.
        static void Press(VertexColorBakingTool tool, string button)
        {
            Call(tool, button);
            while (UiJob.Current != null) UiJob.Current.Advance();
        }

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
        public void ALengthIsWrittenAsInTheFieldBesideIt()
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.AreEqual("0.31", VertexColorBakingTool.Metres(.31f), "The field of the radius writes a point on every computer");
                Assert.AreEqual("1.6", VertexColorBakingTool.Metres(1.57f));
                Assert.AreEqual("12", VertexColorBakingTool.Metres(12.3f));
            }
            finally { CultureInfo.CurrentCulture = before; }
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
        public void ASaveIsOffWithTheReasonAndTheWayOut()
        {
            var tool = Painted(out var entry);
            try
            {
                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.AO);
                Set(tool, "bakedFinalAO", new Dictionary<Mesh, float[]> { { entry.originalMesh, new float[3] } });
                StringAssert.StartsWith("These meshes come from no FBX file", tool.SaveBlockedBy);
                entry.include = false;
                Assert.AreEqual("Every mesh with a result is left out: tick one in UV2 Transfer.", tool.SaveBlockedBy);
                Set(tool, "applySelectedRendererOnly", true);
                StringAssert.StartsWith("Selected Object Only is on", tool.SaveBlockedBy);
                var batches = typeof(VertexColorBakingTool).GetField("pendingLodBatches", Private);
                batches.SetValue(tool, Activator.CreateInstance(batches.FieldType));
                Assert.AreEqual("Wait for the bake to end.", tool.SaveBlockedBy, "The result before it is not what is being baked");
                batches.SetValue(tool, null);
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        const string CrateFile = "Assets/Crate.fbx", BarrelFile = "Assets/Barrel.fbx";

        static MeshAssetOperations.ToolSaveEnd Written(string file) => new MeshAssetOperations.ToolSaveEnd { written = { file }, saved = { file } };

        // What a save was asked to write, as the tab hands it to itself for the end of the save.
        static object Asked(params (string file, Mesh mesh)[] baked)
        {
            var type = typeof(VertexColorBakingTool).GetNestedType("AskedSave", BindingFlags.NonPublic);
            var asked = Activator.CreateInstance(type, true);
            Set(asked, "kind", VertexColorBakingTool.BakeKind.AO);
            Set(asked, "overwritten", true);
            var files = Get<Dictionary<string, List<Mesh>>>(asked, "files");
            foreach (var (file, mesh) in baked) files[file] = new List<Mesh> { mesh };
            return asked;
        }

        // The same for the result the tab holds now.
        static object AskedNow(VertexColorBakingTool tool, Mesh crate)
        {
            var asked = Asked((CrateFile, crate));
            Set(asked, "values", Get<Dictionary<Mesh, float[]>>(tool, "bakedFinalAO"));
            return asked;
        }

        [Test]
        public void ASaveEndsTheUnsavedWorkOfTheFilesItReachedAndOfNoOther()
        {
            var tool = new VertexColorBakingTool();
            Set(tool, "ctx", new UvToolContext());
            Mesh crate = Triangle(), barrel = Triangle();
            Call(tool, "MarkUnsaved", new List<Mesh> { crate, barrel });
            var asked = Asked((CrateFile, crate), (BarrelFile, barrel));
            (UiState state, string text) Said() => Get<(UiState state, string text)?>(tool, "applyOutcome").Value;

            Call(tool, "SaveEnded", asked, new MeshAssetOperations.ToolSaveEnd { cancelled = true });
            Assert.IsNotNull(tool.Unsaved);
            Assert.AreEqual(UiState.Skipped, Said().state);
            Call(tool, "SaveEnded", asked, new MeshAssetOperations.ToolSaveEnd());
            Assert.IsNotNull(tool.Unsaved, "Nothing was written");
            Assert.AreEqual(UiState.Error, Said().state);

            Call(tool, "SaveEnded", asked, Written(CrateFile));
            CollectionAssert.AreEquivalent(new[] { barrel }, Get<HashSet<Mesh>>(tool, "aoUnsaved"), "One of two files");
            Assert.AreEqual(UiState.Warning, Said().state);
            StringAssert.Contains("the result of 1 mesh", Said().text);

            // The file holds the result already: nothing is written, and nothing is left to save.
            Call(tool, "SaveEnded", asked, new MeshAssetOperations.ToolSaveEnd { upToDate = { BarrelFile }, saved = { BarrelFile } });
            Assert.IsNull(tool.Unsaved);
        }

        // A second bake of fewer meshes: the one left out has no result any more, so no save has to wait for it.
        [Test]
        public void ABakeOfFewerMeshesLeavesNoUnsavedWorkOfTheOthers()
        {
            var tool = Painted(out var entry);
            try
            {
                Mesh crate = entry.originalMesh, barrel = Triangle();
                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.AO);
                Call(tool, "MarkUnsaved", new List<Mesh> { crate, barrel });
                Set(tool, "bakedRawAO", new Dictionary<Mesh, float[]> { { crate, new[] { .2f, .4f, .6f } } });
                Call(tool, "FinalizeBake", new List<MeshEntry> { entry });
                CollectionAssert.AreEquivalent(new[] { crate }, Get<HashSet<Mesh>>(tool, "aoUnsaved"));

                Call(tool, "SaveEnded", AskedNow(tool, crate), Written(CrateFile));
                Assert.IsNull(tool.Unsaved);
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        // The window stays live while several files are saved: what is adjusted meanwhile is in none of them.
        [Test]
        public void AResultAdjustedWhileItsSaveRunsIsNotCountedAsSaved()
        {
            var tool = Painted(out var entry);
            try
            {
                var crate = entry.originalMesh;
                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.AO);
                Set(tool, "bakedRawAO", new Dictionary<Mesh, float[]> { { crate, new[] { .2f, .4f, .6f } } });
                Call(tool, "FinalizeBake", new List<MeshEntry> { entry });
                var before = AskedNow(tool, crate);
                Set(tool, "ppBrightness", .2f);
                Call(tool, "AdjustChanged");
                Call(tool, "SaveEnded", before, Written(CrateFile));
                Assert.IsNotNull(tool.Unsaved, "The file holds the result from before the change");
                StringAssert.Contains("Not saved yet: the result of 1 mesh", Get<(UiState state, string text)?>(tool, "applyOutcome").Value.text);

                Call(tool, "SaveEnded", AskedNow(tool, crate), Written(CrateFile));
                Assert.IsNull(tool.Unsaved);
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        [Test]
        public void AStackChangedWhileItsSaveRunsStaysInUse()
        {
            var tool = Painted(out _);
            try
            {
                Set(tool, "layerInUse", true);
                Set(tool, "layerStackText", "the stack as edited since");
                var asked = Asked((CrateFile, null));
                Set(asked, "kind", VertexColorBakingTool.BakeKind.Layers);
                Set(asked, "stackText", "the stack as saved");
                Call(tool, "SaveEnded", asked, Written(CrateFile));
                Assert.IsTrue(Get<bool>(tool, "layerInUse"), "The file holds the stack from before the change");

                Set(asked, "stackText", "the stack as edited since");
                Call(tool, "SaveEnded", asked, Written(CrateFile));
                Assert.IsFalse(Get<bool>(tool, "layerInUse"));
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        [Test]
        public void ASaveOfOneSubmeshLeavesTheMeshUnsaved()
        {
            var tool = new VertexColorBakingTool();
            Set(tool, "ctx", new UvToolContext());
            var crate = Triangle();
            Call(tool, "MarkUnsaved", new List<Mesh> { crate });
            var asked = Asked((CrateFile, crate));
            Set(asked, "submeshOnly", true);
            Call(tool, "SaveEnded", asked, Written(CrateFile));
            Assert.IsNotNull(tool.Unsaved);
        }

        [Test]
        public void TheEndOfASaveIsSaidAsItWas()
        {
            static MeshAssetOperations.ToolSaveEnd End(string[] written = null, string[] unfinished = null, string[] upToDate = null)
            {
                var end = new MeshAssetOperations.ToolSaveEnd();
                end.written.AddRange(written ?? new string[0]);
                end.unfinished.AddRange(unfinished ?? new string[0]);
                end.upToDate.AddRange(upToDate ?? new string[0]);
                return end;
            }
            string[] crate = { CrateFile }, barrel = { BarrelFile };
            Assert.AreEqual((UiState.Ok, "Saved into Crate.fbx."), VertexColorBakingTool.SavedOutcome(End(crate), 1, true, 0));
            var same = VertexColorBakingTool.SavedOutcome(End(upToDate: crate), 1, true, 0);
            Assert.AreEqual(UiState.Ok, same.state);
            StringAssert.StartsWith("Crate.fbx already held this result", same.text);
            var both = VertexColorBakingTool.SavedOutcome(End(crate, upToDate: barrel), 2, true, 0);
            Assert.AreEqual((UiState.Ok, "Saved into Crate.fbx. Barrel.fbx already held it."), both);
            var unfinished = VertexColorBakingTool.SavedOutcome(End(unfinished: crate), 1, true, 0);
            Assert.AreEqual(UiState.Warning, unfinished.state);
            StringAssert.Contains("Saved into Crate.fbx. An import setting of Crate.fbx", unfinished.text);
            var part = VertexColorBakingTool.SavedOutcome(End(crate), 2, true, 0);
            Assert.AreEqual(UiState.Warning, part.state);
            StringAssert.Contains("Files left as they were: 1.", part.text);
            StringAssert.Contains("The model's own file did not change", VertexColorBakingTool.SavedOutcome(End(crate), 1, false, 0).text);
        }

        [Test]
        public void WhatIsLeftToSaveNamesTheButtonThatDoesIt()
        {
            Assert.IsNull(VertexColorBakingTool.UnsavedWords(0, 0, 3));
            Assert.AreEqual("Not saved yet: Overwrite FBX below saves it.", VertexColorBakingTool.UnsavedWords(3, 0, 3));
            StringAssert.StartsWith("Not saved yet (1 of 3 meshes)", VertexColorBakingTool.UnsavedWords(1, 0, 3));
            string scene = VertexColorBakingTool.UnsavedWords(0, 2, 2);
            StringAssert.StartsWith("Not applied yet", scene);
            StringAssert.DoesNotContain("Overwrite FBX", scene, "There is no file to overwrite");
            string mixed = VertexColorBakingTool.UnsavedWords(1, 1, 2);
            StringAssert.Contains("Overwrite FBX", mixed);
            StringAssert.Contains("Apply", mixed);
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

        [TestCase(false)]
        [TestCase(true)]
        public void ATextureKeepsNoneOfTheBakersMapsButItsOwn(bool lighting)
        {
            Color32[] color = new Color32[4], ao = new Color32[4];
            var maps = new RemeshBaker.Maps { color = color, ao = ao, normal = new Color32[4], metal = new Color32[4],
                emission = new Color[4], size = 2, misses = 3, gpuAO = true };
            Assert.AreSame(lighting ? color : ao, TextureAoBakePanel.TakePixels(maps, lighting));
            Assert.IsNull(maps.color); Assert.IsNull(maps.ao); Assert.IsNull(maps.normal);
            Assert.IsNull(maps.metal); Assert.IsNull(maps.emission);
            Assert.AreEqual((2, 3, "GPU"), (maps.size, maps.misses, TextureAoBakePanel.BackendLabel(maps)), "what the tab still says of it");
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
            var held = new[] { carried };
            Assert.IsNull(VertexColorBakingTool.ChangeOf(held, colours, true), "Nothing of them changes");

            stack.layers[0].color = new Color(.5f, .5f, 1f, 1f);
            colours = VertexColorStackEval.Evaluate(stack, new VertexPaintModel(meshes));
            Assert.AreEqual("R and G will be changed.", VertexColorBakingTool.ChangeOf(held, colours, true));
            var plain = VertexColorStackEval.Evaluate(VertexColorStack.Solid(Color.white), new VertexPaintModel(meshes));
            Assert.AreEqual("R, G and B will be replaced.", VertexColorBakingTool.ChangeOf(held, plain, false));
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

        [Test]
        public void AFieldOfNoiseShowsOnAModelWhoseVerticesStandOnWholeMetres()
        {
            var positions = new List<Vector3>();
            for (int x = 0; x < 4; x++)
                for (int y = 0; y < 4; y++)
                    for (int z = 0; z < 4; z++)
                        positions.Add(new Vector3(x, y, z));
            var wall = new VertexPaintMesh { positions = positions.ToArray() };
            var model = new VertexPaintModel(new[] { wall });
            var field = new VertexColorField();

            VertexColorBakingTool.ChooseField(field, VertexColorFieldKind.Noise);
            var values = VertexFields.Of(field, model, wall);
            Assert.Greater(values.Max() - values.Min(), .1f);

            field = new VertexColorField { seed = 7 };
            VertexColorBakingTool.ChooseField(field, VertexColorFieldKind.Noise);
            Assert.AreEqual(7, field.seed, "A seed the user set stays");
        }

        [Test]
        public void AMasksTitleNamesItsFieldAsTheFieldsPopupDoes()
        {
            foreach (VertexColorFieldKind kind in Enum.GetValues(typeof(VertexColorFieldKind)))
            {
                var named = typeof(VertexColorFieldKind).GetField(kind.ToString()).GetCustomAttribute<InspectorNameAttribute>();
                Assert.AreEqual(named?.displayName ?? kind.ToString(), VertexColorBakingTool.KindName(kind));
            }
            Assert.AreEqual("Piece", VertexColorBakingTool.KindName(VertexColorFieldKind.Element), "the word reStruct and Collision have for it");
        }

        // The colours of a mesh: what they were, and what a stack that changes R alone made of them.
        static readonly Color[] Before = { new Color(.2f, .4f, .6f, 1f), new Color(.8f, .8f, .8f, 1f) };
        static readonly Color[] After = { new Color(.1f, .4f, .6f, 1f), new Color(.4f, .8f, .8f, 1f) };
        static readonly string[] Key = { "crate" };

        [Test]
        public void AMeshThatHoldsTheStacksResultStartsFromItsColoursBefore()
        {
            var record = new VertexColorsBefore();
            Assert.AreEqual(VertexColorsBefore.Held.Own, record.Start(Key, After, out var start, out _), "Nothing is known of it");
            Assert.AreSame(After, start);

            record.Keep(Key, Before, After);
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(Key, After, out start, out bool stands));
            CollectionAssert.AreEqual(Before, start);
            Assert.IsTrue(stands);
            Assert.AreEqual(VertexColorsBefore.Held.Own, record.Start(Key, Before, out start, out stands), "An Undo of the write");
            Assert.AreSame(Before, start);
            Assert.IsFalse(stands);
        }

        [Test]
        public void TheRecordThatKnowsTheColoursIsTaken()
        {
            var record = new VertexColorsBefore();
            record.Keep(new[] { "edit" }, Before, Before.Select(c => new Color(0f, c.g, c.b, c.a)).ToArray());
            record.Keep(Key, Before, After);
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(new[] { "copy", "edit", Key[0] }, After, out var start, out bool stands));
            CollectionAssert.AreEqual(Before, start);
            Assert.IsTrue(stands);
            Assert.AreEqual(VertexColorsBefore.Held.Changed, record.Start(new[] { "edit" }, After, out start, out _));
            Assert.AreSame(After, start);
        }

        [Test]
        public void AChannelChangedAfterTheStackIsTakenAsItIsNow()
        {
            var record = new VertexColorsBefore();
            record.Keep(Key, Before, After);
            var occlusionInG = After.Select(c => new Color(c.r, .1f, c.b, c.a)).ToArray();
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(Key, occlusionInG, out var start, out _));
            Assert.AreEqual(new Color(.2f, .1f, .6f, 1f), start[0]);
            Assert.AreEqual(new Color(.8f, .1f, .8f, 1f), start[1]);

            var paintedOver = After.Select(c => new Color(.9f, c.g, c.b, c.a)).ToArray();
            Assert.AreEqual(VertexColorsBefore.Held.Changed, record.Start(Key, paintedOver, out start, out _));
            Assert.AreSame(paintedOver, start);
        }

        [Test]
        public void AMeshWithoutColoursIsWithoutThemAgainUnderItsStack()
        {
            var record = new VertexColorsBefore();
            record.Keep(Key, null, After);
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(Key, After, out var start, out _));
            Assert.IsNull(start);
            Assert.AreEqual(VertexColorsBefore.Held.Own, record.Start(Key, null, out start, out _));
        }

        [Test]
        public void AWriteUndoneLeavesTheOneBeforeIt()
        {
            var record = new VertexColorsBefore();
            record.Keep(Key, Before, After);
            var second = After.Select(c => new Color(0f, c.g, c.b, c.a)).ToArray();
            record.Keep(Key, Before, second);
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(Key, second, out var start, out bool stands));
            CollectionAssert.AreEqual(Before, start);
            Assert.IsTrue(stands);
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(Key, After, out start, out stands));
            CollectionAssert.AreEqual(Before, start);
            Assert.IsFalse(stands, "The last write is gone from the mesh");
        }

        [Test]
        public void AMeshNamedLaterKeepsItsRecordUnderBothNames()
        {
            var record = new VertexColorsBefore();
            record.Keep(new[] { "id:5" }, Before, After);
            Assert.IsFalse(record.AlsoUnder(new[] { "id:6", "in:6" }), "Nothing is known of it");
            Assert.IsTrue(record.AlsoUnder(new[] { "id:5", "in:5" }));
            Assert.IsFalse(record.AlsoUnder(new[] { "id:5", "in:5" }), "Named already");
            Assert.AreEqual(VertexColorsBefore.Held.Result, record.Start(new[] { "in:5" }, After, out var start, out _));
            CollectionAssert.AreEqual(Before, start);
        }

        [Test]
        public void TheColoursBeforeAreKeptBetweenSessions()
        {
            var record = new VertexColorsBefore();
            Assert.IsFalse(VertexColorStackStore.SaveColours(folder, "crate", record, _ => true), "Nothing to keep");
            var bright = new[] { new Color(1.75f, .5f, .25f, 1f), Color.white };
            record.Keep(new[] { "id:5", "file:1" }, bright, After);
            record.Keep(new[] { "file:2" }, null, After);
            Assert.IsTrue(VertexColorStackStore.SaveColours(folder, "crate", record, key => !key.StartsWith("id:")));

            var read = VertexColorStackStore.LoadColours(folder, "crate");
            Assert.AreEqual(VertexColorsBefore.Held.Result, read.Start(new[] { "file:1" }, After, out var start, out _));
            CollectionAssert.AreEqual(bright, start, "A colour past 1 too");
            Assert.AreEqual(VertexColorsBefore.Held.Result, read.Start(new[] { "file:2" }, After, out start, out _));
            Assert.IsNull(start);
            Assert.AreEqual(VertexColorsBefore.Held.Own, read.Start(new[] { "id:5" }, After, out _, out _), "A name of the last session means another mesh now");

            string path = VertexColorStackStore.ColoursPathFor(folder, "crate");
            byte[] whole = File.ReadAllBytes(path);
            File.WriteAllBytes(path, whole.Take(whole.Length - 3).ToArray());
            Assert.IsTrue(VertexColorStackStore.LoadColours(folder, "crate").IsEmpty, "Cut off: nothing of it is taken");
            Assert.IsTrue(VertexColorStackStore.LoadColours(folder, "barrel").IsEmpty);
        }

        [Test]
        public void AReadOfTheColoursBeforeFindsTheLastWriteAskedFor()
        {
            var record = new VertexColorsBefore();
            VertexColorStackStore.SaveColoursLater(folder, "crate", record, _ => true);
            Assert.IsTrue(VertexColorStackStore.LoadColours(folder, "crate").IsEmpty, "Nothing to keep");
            for (int mesh = 0; mesh < 8; mesh++)
            {
                record.Keep(new[] { "file:" + mesh }, Before, After);
                VertexColorStackStore.SaveColoursLater(folder, "crate", record, _ => true);
            }
            record.Keep(new[] { "file:late" }, Before, After);

            var read = VertexColorStackStore.LoadColoursAhead(folder, "crate").Colours;
            for (int mesh = 0; mesh < 8; mesh++)
                Assert.AreEqual(VertexColorsBefore.Held.Result, read.Start(new[] { "file:" + mesh }, After, out _, out _));
            Assert.AreEqual(VertexColorsBefore.Held.Own, read.Start(new[] { "file:late" }, After, out _, out _), "Kept after the last write was asked for");

            VertexColorStackStore.SaveColoursLater(folder, "barrel", record, _ => true);
            VertexColorStackStore.FinishColours();
            Assert.IsTrue(File.Exists(VertexColorStackStore.ColoursPathFor(folder, "barrel")));
        }

        // Read without its record, a painted mesh would be painted over its own result.
        [Test]
        public void TheMeshesWaitForTheColoursBefore()
        {
            var tool = Halving(out var entry);
            using var arrived = new ManualResetEventSlim();
            try
            {
                var record = new VertexColorsBefore();
                record.Keep(new[] { "id:" + entry.originalMesh.SessionId() }, Enumerable.Repeat(Color.white, 3).ToArray(), entry.originalMesh.colors);
                var read = new VertexColorStackStore.ColoursAhead(() =>
                {
                    arrived.Wait();
                    return record;
                });
                Set(tool, "layerBeforeRead", read);
                Set(tool, "layerModel", null);
                Set(tool, "layerDirty", true);
                Call(tool, "StepLayers", long.MaxValue);
                Assert.IsNull(Get<VertexPaintModel>(tool, "layerModel"));

                arrived.Set();
                Assert.IsTrue(SpinWait.SpinUntil(() => read.Ended, 10000));
                Call(tool, "StepLayers", long.MaxValue);
                Assert.AreEqual(1f, Get<VertexPaintModel>(tool, "layerModel").meshes[0].colors[0].r, ByteStep);
            }
            finally
            {
                arrived.Set();
                Call(tool, "ForgetLayers");
            }
        }

        [Test]
        public void AStackKnowsWhetherItReadsTheColoursThere()
        {
            var stack = VertexColorStack.Solid(Color.red);
            stack.startFromExisting = false;
            Assert.IsFalse(stack.ReadsColours);
            stack.startFromExisting = true;
            Assert.IsTrue(stack.ReadsColours);
            stack.startFromExisting = false;
            var term = new VertexColorMaskTerm();
            stack.layers[0].masks.Add(term);
            Assert.IsFalse(stack.ReadsColours);
            term.field.kind = VertexColorFieldKind.Channel;
            term.field.channel = AOTargetChannel.VertexColorG;
            Assert.IsTrue(stack.ReadsColours, "A mask of a colour channel");
            term.field.channel = AOTargetChannel.UV0_X;
            Assert.IsFalse(stack.ReadsColours);
            stack.layers[0].source = VertexColorSourceKind.Existing;
            Assert.IsTrue(stack.ReadsColours);
            stack.layers[0].enabled = false;
            Assert.IsFalse(stack.ReadsColours);
        }

        // Reverse UV saved and the model read again: its file holds that result, so the UVs have nothing to write. The stack has.
        [Test]
        public void AStackIsSavedWhereTheFileHoldsAReverseUvResult()
        {
            var tool = Painted(out var entry);
            var copies = new List<Mesh>();
            try
            {
                entry.reverseTransferJson = "ancestry";
                Set(tool, "layerInUse", true);
                var saved = tool.SaveEntries(copies);
                Assert.AreEqual(1, saved.Count);
                Assert.That(saved[0].originalMesh.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)));

                Press(tool, "ApplyLayers");
                Set(tool, "layerInUse", false);
                Assert.AreEqual(1, tool.SaveEntries(copies).Count, "What Apply wrote is saved too");
            }
            finally
            {
                Call(tool, "ForgetLayers");
                owned.AddRange(copies);
            }
        }

        // A byte of a colour, either way.
        const float ByteStep = 2f / 255f;

        // The tab with a mesh of .8 grey under a stack that halves the colours there.
        VertexColorBakingTool Halving(out MeshEntry entry)
        {
            var tool = Painted(out entry);
            entry.originalMesh.colors = Enumerable.Repeat(new Color(.8f, .8f, .8f, 1f), 3).ToArray();
            var stack = VertexColorStack.Solid(new Color(.5f, .5f, .5f, 1f));
            stack.startFromExisting = true;
            stack.layers[0].blend = VertexColorBlend.Multiply;
            Set(tool, "layerStack", stack);
            return tool;
        }

        // The meshes read anew and the stack worked out for them, as the ticks do it: the red of the first vertex.
        static float ReadAgain(VertexColorBakingTool tool)
        {
            Call(tool, "ForgetLayers");
            tool.CheckLayerTargetsNow();
            Set(tool, "layerResultMeshes", 0);
            Set(tool, "layerChangedMeshes", 0);
            var model = tool.ReadLayerModel();
            var colours = VertexColorStackEval.Evaluate(Get<VertexColorStack>(tool, "layerStack"), model);
            Set(tool, "layerModel", model);
            Set(tool, "layerColors", colours);
            Set(tool, "layerDirty", false);
            return colours[0][0].r;
        }

        // Applied, left, read again: the same colours come out, not the stack laid over its own result.
        [Test]
        public void AStackAppliedAndReadAgainIsNotLaidOnTwice()
        {
            var tool = Halving(out var entry);
            try
            {
                var mesh = entry.originalMesh;
                Assert.AreEqual(.4f, ReadAgain(tool), ByteStep);
                Press(tool, "ApplyLayers");
                Assert.AreEqual(.4f, mesh.colors[0].r, ByteStep, "The mesh holds the result");

                Assert.AreEqual(.4f, ReadAgain(tool), ByteStep);
                Press(tool, "ApplyLayers");
                Assert.AreEqual(.4f, mesh.colors[0].r, ByteStep, "Applied twice is as applied once");
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        // Written over many frames, an Apply is one step of the Undo, and the model read before it stands for it still.
        [Test]
        public void AnApplyOverSeveralFramesIsTakenBackByOneUndo()
        {
            var tool = Painted(3, out var entries);
            try
            {
                tool.meshRunSlice = 0;
                var model = Get<VertexPaintModel>(tool, "layerModel");
                Press(tool, "ApplyLayers");
                foreach (var entry in entries) Assert.That(entry.originalMesh.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)));
                tool.CheckLayerTargetsNow();
                Assert.AreSame(model, Get<VertexPaintModel>(tool, "layerModel"), "Nothing changed but what Apply wrote");

                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.AO);
                Set(tool, "bakedFinalAO", entries.ToDictionary(e => e.originalMesh, e => new[] { 1f, 1f, 1f }));
                Set(tool, "channelType", 0);
                Set(tool, "channelComp", 1);
                Press(tool, "ApplyToMesh");
                foreach (var entry in entries) Assert.That(entry.originalMesh.colors32, Is.All.EqualTo(new Color32(255, 255, 0, 255)));
                Undo.PerformUndo();
                foreach (var entry in entries) Assert.That(entry.originalMesh.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)), "The occlusion is taken back");
                Undo.PerformUndo();
                foreach (var entry in entries) Assert.IsEmpty(entry.originalMesh.colors32, "The stack is taken back");
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        // Cancel leaves what was written with its undo, says how far it came, and has the model read again.
        [Test]
        public void AnApplyCancelledSaysWhichMeshesHoldTheResult()
        {
            var tool = Painted(3, out var entries);
            Action<Mesh> cancel = _ => UiJob.Current?.Cancel();
            try
            {
                tool.meshRunSlice = 0;
                VertexChannels.Changed += cancel;
                Press(tool, "ApplyLayers");
                Assert.AreEqual(1, entries.Count(e => e.originalMesh.colors32.Length > 0));
                var said = Get<(UiState state, string text)?>(tool, "applyOutcome");
                Assert.AreEqual(UiState.Skipped, said?.state);
                StringAssert.Contains("Applied to 1 of 3 meshes", said?.text);
                Assert.IsTrue(Get<bool>(tool, "layerCheckDue"), "The colours are worked out again for the meshes as they are");
                Undo.PerformUndo();
                Assert.IsTrue(entries.All(e => e.originalMesh.colors32.Length == 0));
            }
            finally
            {
                VertexChannels.Changed -= cancel;
                Call(tool, "ForgetLayers");
            }
        }

        // The values of the meshes are the result once all are read; before that, and where none are stored, the earlier one stays.
        [Test]
        public void LoadFromMeshTakesTheResultWhenEveryMeshIsRead()
        {
            var tool = Painted(2, out var entries);
            try
            {
                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.AO);
                Set(tool, "channelType", 0);
                Set(tool, "channelComp", 0);
                Press(tool, "LoadFromMesh");
                Assert.IsNull(Get<Dictionary<Mesh, float[]>>(tool, "bakedRawAO"), "The meshes have no colours");
                StringAssert.StartsWith("Nothing is stored", Get<(UiState state, string text)?>(tool, "bakeOutcome")?.text);

                foreach (var entry in entries) entry.originalMesh.colors32 = Enumerable.Repeat(new Color32(51, 0, 0, 255), 3).ToArray();
                Call(tool, "LoadFromMesh");
                UiJob.Current.Cancel();
                while (UiJob.Current != null) UiJob.Current.Advance();
                Assert.IsNull(Get<Dictionary<Mesh, float[]>>(tool, "bakedRawAO"));
                Assert.AreEqual(UiState.Skipped, Get<(UiState state, string text)?>(tool, "bakeOutcome")?.state);

                Press(tool, "LoadFromMesh");
                var read = Get<Dictionary<Mesh, float[]>>(tool, "bakedRawAO");
                CollectionAssert.AreEquivalent(entries.Select(e => e.originalMesh), read.Keys);
                foreach (var values in read.Values) Assert.That(values, Is.All.EqualTo(.2f).Within(1e-3f));
                Assert.IsNull(Get<(UiState state, string text)?>(tool, "bakeOutcome"));
            }
            finally
            {
                Call(tool, "ClearResults");
                Call(tool, "ForgetLayers");
            }
        }

        // The window went to another model while the values were read: they are not that model's result.
        [Test]
        public void LoadFromMeshLeavesNoResultOfAModelThatWasLeft()
        {
            var tool = Painted(2, out var entries);
            try
            {
                tool.meshRunSlice = 0;
                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.AO);
                Set(tool, "channelType", 0);
                Set(tool, "channelComp", 0);
                foreach (var entry in entries) entry.originalMesh.colors32 = Enumerable.Repeat(new Color32(51, 0, 0, 255), 3).ToArray();
                Call(tool, "LoadFromMesh");
                Get<UvToolContext>(tool, "ctx").MeshEntries.Clear();
                while (UiJob.Current != null) UiJob.Current.Advance();
                Assert.IsTrue(Get<bool>(tool, "resultCheckQueued"), "What was read is held against the model there is now");
                Call(tool, "CheckResultsNow");
                Assert.IsNull(Get<Dictionary<Mesh, float[]>>(tool, "bakedRawAO"));
            }
            finally
            {
                Call(tool, "ClearResults");
                Call(tool, "ForgetLayers");
            }
        }

        // While Apply writes, the model wears its own meshes and the stack is the one Apply was pressed for; cancelled before
        // it wrote anything, the preview is there again.
        [Test]
        public void TheStackAndTheModelsMeshesStandWhileApplyWrites()
        {
            var tool = Painted(3, out var entries);
            Action<Mesh> show = null;
            try
            {
                tool.meshRunSlice = 0;
                Set(tool, "shown", true);
                Set(tool, "layerInUse", true);
                Set(tool, "layerPreviewOn", true);
                var stack = Get<VertexColorStack>(tool, "layerStack");
                var preview = Get<VertexColorPreview>(tool, "layerPreview");
                Call(tool, "ShowLayerPreview");
                Assert.IsTrue(preview.On, "The preview is on");

                Call(tool, "ApplyLayers");
                Call(tool, "TakeLayerStack");
                Assert.AreSame(stack, Get<VertexColorStack>(tool, "layerStack"));
                UiJob.Current.Cancel();
                while (UiJob.Current != null) UiJob.Current.Advance();
                Assert.IsTrue(entries.All(e => e.originalMesh.colors32.Length == 0), "Nothing was written");
                Assert.IsTrue(preview.On, "The preview is back");

                // As a click on a part of the listed root does it, with each mesh written.
                int asked = 0, shown = 0;
                show = _ =>
                {
                    if (UiJob.Current == null) return;
                    asked++;
                    Call(tool, "ShowLayerPreview");
                    if (preview.On) shown++;
                };
                VertexChannels.Changed += show;
                Press(tool, "ApplyLayers");
                VertexChannels.Changed -= show;
                Assert.Greater(asked, 0, "Asked for while Apply writes");
                Assert.AreEqual(0, shown, "No preview while Apply writes");
                foreach (var entry in entries) Assert.That(entry.originalMesh.colors32, Is.All.EqualTo(new Color32(255, 0, 0, 255)));
            }
            finally
            {
                VertexChannels.Changed -= show;
                UiJob.Current?.Cancel();
                while (UiJob.Current != null) UiJob.Current.Advance();
                Call(tool, "ForgetLayers");
            }
        }

        // Applied in a scene never saved, a mesh of that scene is known by this session alone: saved then, the scene names the
        // object showing it, and the next session finds the colours before by that name.
        [Test]
        public void TheColoursBeforeAreKeptOnceTheSceneIsSaved()
        {
            string name = "MeshLabBakingScene_" + Guid.NewGuid().ToString("N");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var tool = Halving(out var entry);
            try
            {
                var painted = entry.renderer.gameObject;
                Set(tool, "stackOwner", painted);
                Set(tool, "stackUnkept", true);
                ReadAgain(tool);
                Press(tool, "ApplyLayers");
                Call(tool, "KeepLayerStack");
                Assert.IsTrue(Get<bool>(tool, "stackOnlyHere"), "Nothing to keep it by yet");

                AssetDatabase.CreateFolder("Assets", name);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, "Assets/" + name + "/Painted.unity"));
                tool.CheckLayerTargetsNow();
                Call(tool, "KeepLayerStack");

                AssertKeptFor(entry, VertexColorStackStore.KeyOf(painted, null));
            }
            finally
            {
                Call(tool, "ForgetLayers");
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset("Assets/" + name);
            }
        }

        // An object made since its scene was saved last has no lasting name either, until the next save. The tab looks for it as it
        // is left too: the scene may have been saved just before.
        [Test]
        public void TheColoursBeforeOfANewObjectAreKeptWithTheNextSaveOfItsScene()
        {
            string name = "MeshLabBakingScene_" + Guid.NewGuid().ToString("N");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.CreateFolder("Assets", name);
            VertexColorBakingTool tool = null;
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, "Assets/" + name + "/Painted.unity"));
                tool = Halving(out var entry);
                // A model of an FBX file: its stack is kept by the file, whatever its scene is.
                Set(tool, "stackKey", "crate");
                ReadAgain(tool);
                Press(tool, "ApplyLayers");
                EditorSceneManager.MarkSceneDirty(scene);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
                Call(tool, "LeaveLayerStack");
                AssertKeptFor(entry, "crate");
            }
            finally
            {
                if (tool != null) Call(tool, "ForgetLayers");
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset("Assets/" + name);
            }
        }

        // The next session finds the colours before by the name the saved scene gives the object.
        void AssertKeptFor(MeshEntry entry, string stackKey)
        {
            var kept = VertexColorStackStore.LoadColours(folder, stackKey);
            string shownBy = "in:" + GlobalObjectId.GetGlobalObjectIdSlow(entry.renderer);
            Assert.AreEqual(VertexColorsBefore.Held.Result, kept.Start(new[] { shownBy }, entry.originalMesh.colors, out var start, out _));
            Assert.AreEqual(.8f, start[0].r, ByteStep);
        }

        // UV2 Transfer shows the model through copies of its meshes: a copy of a painted one carries the result and has no
        // record of its own.
        [Test]
        public void ACopyOfAPaintedMeshIsNotPaintedAgain()
        {
            var tool = Halving(out var entry);
            try
            {
                ReadAgain(tool);
                Press(tool, "ApplyLayers");
                var copy = Object.Instantiate(entry.originalMesh);
                owned.Add(copy);
                entry.transferredMesh = copy;
                Assert.AreEqual(.4f, ReadAgain(tool), ByteStep);
                Assert.AreEqual(1, Get<int>(tool, "layerResultMeshes"), "It is said that the mesh holds the result");

                // While the model is not read, the variants ask for the colours before by mesh.
                Call(tool, "ForgetLayers");
                var input = (Dictionary<Mesh, Color[]>)typeof(VertexColorBakingTool).GetMethod("LayerStackInput", Private)
                    .Invoke(tool, new object[] { new List<MeshEntry> { entry } });
                Assert.AreEqual(.8f, input[copy][0].r, ByteStep);

                // Welded: the colours before are of other vertices, so the copy's own are taken, with the warning.
                var welded = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one }, triangles = new[] { 0, 2, 1, 1, 2, 3 } };
                welded.colors = Enumerable.Repeat(copy.colors[0], 4).ToArray();
                welded.RecalculateNormals();
                owned.Add(welded);
                entry.transferredMesh = welded;
                ReadAgain(tool);
                Assert.AreEqual(1, Get<int>(tool, "layerChangedMeshes"));
            }
            finally { Call(tool, "ForgetLayers"); }
        }

        // A save writes the colours into an unsaved edit of the mesh as well: the edit is known as holding them.
        [Test]
        public void AnEditThatTakesTheSavedColoursKeepsTheOnesBefore()
        {
            var tool = Halving(out var entry);
            try
            {
                var edit = Object.Instantiate(entry.fbxMesh);
                owned.Add(edit);
                entry.originalMesh = entry.sceneEditMesh = edit;
                ReadAgain(tool);
                Set(tool, "layerInUse", true);
                // The mesh of the test comes from no file.
                var asked = Asked(("", null));
                Set(asked, "kind", VertexColorBakingTool.BakeKind.Layers);
                Call(tool, "AskColours", asked);
                Call(tool, "SaveEnded", asked, Written(""));

                var saved = Enumerable.Repeat(new Color(.4f, .4f, .4f, 1f), 3).ToArray();
                Assert.AreEqual(VertexColorsBefore.Held.Result, Get<VertexColorsBefore>(tool, "layerBefore")
                    .Start(new[] { "id:" + edit.SessionId() }, saved, out var start, out _));
                Assert.AreEqual(.8f, start[0].r, ByteStep);
            }
            finally { Call(tool, "ForgetLayers"); }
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

                Set(tool, "bakeKind", VertexColorBakingTool.BakeKind.Layers);
                StringAssert.StartsWith("Saves the colours of the stack", tool.SaveNote);
                Call(tool, "OpenVariant", 1);
                StringAssert.StartsWith("The variant \"Blue\" is open", tool.SaveNote, "A save would write it into the model's own file");
                Assert.AreSame(variants[1].stack, Get<VertexColorStack>(tool, "layerStack"), "The variant's own stack, not a copy");
                Assert.IsTrue(Get<bool>(tool, "layerInUse"), "It is shown on the model");
                Call(tool, "RemoveVariant", 0);
                Assert.AreEqual(0, Get<int>(tool, "editedVariant"), "Blue is open and first now");

                Call(tool, "OpenVariant", -1);
                StringAssert.StartsWith("Saves the colours of the stack", tool.SaveNote);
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
            Assert.AreEqual(CrateFile, VertexColorBakingTool.VariantSource(new[] { "", CrateFile, "Assets/crate.FBX" }, out string problem));
            Assert.IsNull(problem);
            Assert.IsNull(VertexColorBakingTool.VariantSource(new[] { CrateFile, BarrelFile }, out problem));
            StringAssert.Contains("one FBX file", problem);
            Assert.IsNull(VertexColorBakingTool.VariantSource(new string[] { null }, out problem));
            Assert.IsNotNull(problem);
            Assert.AreEqual("Assets/Props/Crate_Red.fbx", VariantExportPipeline.OutputFbxPath("Assets/Props/Crate.fbx", "Red"));
        }

        static VariantExportPipeline.Variant Suffixed(string name) => new VariantExportPipeline.Variant { suffix = name };

        [Test]
        public void AVariantsPrefabThereIsNamedBeforeItIsReplaced()
        {
            const string Fbx = "Assets/Props/Crate.fbx", Prefab = "Assets/Prefabs/Crate.prefab";
            Assert.AreEqual("Assets/Prefabs/Crate_Red.prefab", VariantExportPipeline.OutputPrefabPath(Prefab, "Red"));
            Assert.IsNull(VariantExportPipeline.OutputPrefabPath(Fbx, "Red"), "The scene shows the model itself: no prefab is saved");
            Assert.IsNull(VariantExportPipeline.OutputPrefabPath(null, "Red"));

            // Red has both files there, Blue only its prefab, Green none.
            var there = new HashSet<string> { "Assets/Props/Crate_Red.fbx", "Assets/Prefabs/Crate_Red.prefab", "Assets/Prefabs/Crate_Blue.prefab" };
            var variants = new List<VariantExportPipeline.Variant> { Suffixed("Red"), Suffixed("Blue"), Suffixed("Green") };
            Assert.AreEqual("Crate_Red.fbx (replaces the file there and Crate_Red.prefab)", VertexColorBakingTool.VariantFileWords(Fbx, Prefab, "Red", there.Contains));
            Assert.AreEqual("Crate_Blue.fbx (replaces Crate_Blue.prefab)", VertexColorBakingTool.VariantFileWords(Fbx, Prefab, "Blue", there.Contains));
            Assert.AreEqual("Crate_Green.fbx", VertexColorBakingTool.VariantFileWords(Fbx, Prefab, "Green", there.Contains));

            FbxOverwriteChoice asked = null;
            FbxOverwritePrompt.Answer = choice => { asked = choice; return new HashSet<string> { "Assets/Prefabs/Crate_Blue.prefab" }; };
            var written = VertexColorBakingTool.VariantsToWrite(variants, Fbx, Prefab, there.Contains);
            CollectionAssert.AreEquivalent(new[] { "Assets/Props/Crate_Red.fbx", "Assets/Prefabs/Crate_Blue.prefab" }, asked.rows.Select(r => r.path));
            StringAssert.Contains("Crate_Red.prefab, Crate_Blue.prefab", asked.Loses);
            CollectionAssert.AreEqual(new[] { "Blue", "Green" }, written.Select(v => v.suffix), "Red was unticked, Green replaces nothing");

            FbxOverwritePrompt.Answer = _ => null;
            Assert.IsEmpty(VertexColorBakingTool.VariantsToWrite(variants, Fbx, Prefab, there.Contains), "Cancelled");
            FbxOverwritePrompt.Answer = _ => { Assert.Fail("Nothing is replaced: nothing to ask"); return null; };
            Assert.AreEqual(1, VertexColorBakingTool.VariantsToWrite(new List<VariantExportPipeline.Variant> { Suffixed("Green") }, Fbx, Prefab, there.Contains).Count);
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
            var tool = Painted(1, out var entries);
            entry = entries[0];
            return tool;
        }

        VertexColorBakingTool Painted(int meshes, out List<MeshEntry> entries)
        {
            var root = new GameObject("Model");
            owned.Add(root);
            entries = new List<MeshEntry>();
            for (int i = 0; i < meshes; i++)
            {
                var go = new GameObject("Painted");
                owned.Add(go);
                if (meshes > 1) go.transform.SetParent(root.transform);
                var mesh = Triangle();
                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                entries.Add(new MeshEntry { originalMesh = mesh, fbxMesh = mesh, meshFilter = filter, renderer = go.AddComponent<MeshRenderer>(), include = true });
            }
            var context = new UvToolContext();
            context.MeshEntries.AddRange(entries);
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
