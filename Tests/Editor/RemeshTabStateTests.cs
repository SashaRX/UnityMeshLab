using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests.Editor
{
    /// <summary>
    /// The Remesh &amp; Bake tab as the user reads it: which stages are of the settings and model shown, where a run
    /// stopped, and whose result is held while it is not saved.
    /// </summary>
    public sealed class RemeshTabStateTests
    {
        static readonly RemeshPipeline.Stage[] Stages =
            { RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify, RemeshPipeline.Stage.Unwrap, RemeshPipeline.Stage.Bake };

        static T Field<T>(RemeshBakeTool tool, string name) =>
            (T)typeof(RemeshBakeTool).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool);

        // Boxes at 64 pixels: the whole run in a moment, with no compute shader.
        static void Quick(RemeshSettings s)
        {
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RemeshSettings { sourceShape = RemeshShape.BoundingBox, simplify = false,
                textureResolution = 64, bakeSamples = 1, minPartSize = 0, minRodVoxels = 0, gpuProjection = false }), s);
        }

        [UnityTest]
        public IEnumerator AResultStaysWithItsModelAndEveryStageAfterAChangeIsOutOfDate()
        {
            var house = GameObject.CreatePrimitive(PrimitiveType.Cube); house.name = "House";
            var tree = GameObject.CreatePrimitive(PrimitiveType.Cube); tree.name = "Tree";
            var previous = Selection.objects;
            var tool = new RemeshBakeTool(); IUvToolUnsaved unsaved = tool;
            var pipeline = Field<RemeshPipeline>(tool, "pipeline"); var settings = Field<RemeshSettings>(tool, "settings");
            string saved = JsonUtility.ToJson(settings);
            try
            {
                Quick(settings);
                Assert.IsNull(unsaved.Unsaved);
                Selection.activeGameObject = house; tool.FollowSelection(); Assert.AreSame(house, tool.Source);
                var run = pipeline.Run(house, settings, RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Bake);
                while (!run.IsCompleted) yield return null;
                Assert.IsTrue(run.Result, pipeline.Status);
                Assert.AreEqual("the remeshed model", unsaved.Unsaved);
                Assert.AreSame(house, ((IUvToolWorkRoot)tool).WorkRoot, "The window goes back to the original the result was made from.");
                foreach (var stage in Stages)
                    Assert.That(tool.StageRow(stage).State, Is.EqualTo(UiState.Ok).Or.EqualTo(UiState.Warning), stage.ToString());

                settings.keepHierarchy = true;
                Assert.AreEqual(UiState.Stale, tool.StageRow(RemeshPipeline.Stage.Remesh).State);
                Assert.IsNull(tool.StageRow(RemeshPipeline.Stage.Remesh).StaleWords, "its own settings changed");
                foreach (var stage in Stages.Skip(1))
                {
                    Assert.AreEqual(UiState.Stale, tool.StageRow(stage).State, stage.ToString());
                    Assert.AreEqual("an earlier stage changed", tool.StageRow(stage).StaleWords);
                }
                settings.keepHierarchy = false;

                Selection.activeGameObject = tree; tool.FollowSelection();
                Assert.AreSame(house, tool.Source, "The tab stays with the model whose result is not saved.");
                tool.SetSource(tree);
                Assert.AreEqual("of another model", tool.StageRow(RemeshPipeline.Stage.Bake).StaleWords);
                tool.SetSource(house);

                unsaved.DropUnsaved();
                Assert.IsNull(unsaved.Unsaved); Assert.AreEqual(0, pipeline.Nodes.Count);
                Assert.IsNull(((IUvToolWorkRoot)tool).WorkRoot);
                Assert.AreSame(tree, tool.Source, "The selection the work kept back is taken once it is dropped.");
            }
            finally
            {
                Selection.objects = previous;
                JsonUtility.FromJsonOverwrite(saved, settings);
                tool.OnWindowClosing();
                Object.DestroyImmediate(house); Object.DestroyImmediate(tree);
            }
        }

        [UnityTest]
        public IEnumerator ASavedResultLetsTheTabFollowTheSelectionAgain()
        {
            var house = GameObject.CreatePrimitive(PrimitiveType.Cube); var tree = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var previous = Selection.objects;
            var tool = new RemeshBakeTool(); var pipeline = Field<RemeshPipeline>(tool, "pipeline"); var settings = new RemeshSettings();
            try
            {
                Quick(settings);
                tool.SetSource(house);
                var run = pipeline.Run(house, settings, RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Bake);
                while (!run.IsCompleted) yield return null;
                Assert.IsTrue(run.Result, pipeline.Status);
                pipeline.MarkSaved();
                Assert.IsNull(((IUvToolUnsaved)tool).Unsaved);
                Assert.IsNull(((IUvToolWorkRoot)tool).WorkRoot, "A saved result keeps the window with no model.");
                Selection.activeGameObject = tree; tool.FollowSelection();
                Assert.AreSame(tree, tool.Source);
                Assert.IsTrue(pipeline.Has(RemeshPipeline.Stage.Bake), "The result is still there to look at.");
            }
            finally
            {
                Selection.objects = previous; tool.OnWindowClosing();
                Object.DestroyImmediate(house); Object.DestroyImmediate(tree);
            }
        }

        [UnityTest]
        public IEnumerator AStoppedRunIsAnErrorOfItsStageUntilTheNextRun()
        {
            var empty = new GameObject("Empty"); var tool = new RemeshBakeTool(); var pipeline = Field<RemeshPipeline>(tool, "pipeline");
            try
            {
                LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("no mesh to remesh"));
                var run = pipeline.Run(empty, new RemeshSettings(), RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Prepare);
                while (!run.IsCompleted) yield return null;
                Assert.IsFalse(run.Result);
                Assert.AreEqual(RemeshPipeline.Stage.Prepare, pipeline.FailedStage);
                StringAssert.Contains("no mesh", pipeline.Failure);
                var row = tool.StageRow(RemeshPipeline.Stage.Remesh);
                Assert.AreEqual(UiState.Error, row.State);
                StringAssert.Contains("stopped by an error", UiStageRow.HeaderText(row));
                Assert.AreEqual(UiState.NotRun, tool.StageRow(RemeshPipeline.Stage.Simplify).State);
            }
            finally { tool.OnWindowClosing(); Object.DestroyImmediate(empty); }
        }

        // The guide waits for a model to be chosen, and asks the tab: the window knows no model without a LODGroup.
        [Test]
        public void ARootOfSeveralMeshesIsTheTabsModelWithoutALodGroup()
        {
            var stall = new GameObject("Stall"); var tool = new RemeshBakeTool();
            try
            {
                for (int i = 0; i < 2; ++i) GameObject.CreatePrimitive(PrimitiveType.Cube).transform.SetParent(stall.transform);
                Assert.IsTrue(((IUvToolOwnModel)tool).Model == null);
                tool.SetSource(stall);
                Assert.AreSame(stall, ((IUvToolOwnModel)tool).Model);
            }
            finally { tool.OnWindowClosing(); Object.DestroyImmediate(stall); }
        }

        [Test]
        public void BeforeARunTheStatusSaysNothingAndTheButtonSaysWhatItNeeds()
        {
            var tool = new RemeshBakeTool();
            try { Assert.IsEmpty(Field<RemeshPipeline>(tool, "pipeline").Status); }
            finally { tool.OnWindowClosing(); }
        }

        [Test]
        public void TheTileOfTheOriginalSaysThatNoneIsChosenAndNotThatItIsNotMade()
        {
            Assert.AreEqual("No model", RemeshPreview.NotThereWords(RemeshPreview.Stage.Source, false));
            Assert.AreEqual("Not read yet", RemeshPreview.NotThereWords(RemeshPreview.Stage.Source, true));
            Assert.AreEqual("Not made yet", RemeshPreview.NotThereWords(RemeshPreview.Stage.Result, true));
            Assert.AreEqual("Not made yet", RemeshPreview.NotThereWords(RemeshPreview.Stage.Closure, false));
        }

        // Reset All Settings is off while nothing is changed: that is how a user sees that the settings are of an earlier model.
        [Test]
        public void ASettingChangedInAnyStageIsNoDefaultAndAResetIsOne()
        {
            var s = new RemeshSettings();
            Assert.IsTrue(s.IsDefault);
            Assert.IsTrue(RemeshSettings.FromSavedJson(JsonUtility.ToJson(s)).IsDefault, "as it comes back from the last session");
            s.targetTriangles = 500; Assert.IsFalse(s.IsDefault, "a main setting");
            s.targetTriangles = 0; Assert.IsTrue(s.IsDefault);
            s.dilationRadius = 0; Assert.IsFalse(s.IsDefault, "one in the Fine-tuning of a closed stage");
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RemeshSettings()), s);
            Assert.IsTrue(s.IsDefault);
        }

        [Test]
        public void AStageSaysWhatItWillDoBeforeItRan()
        {
            var s = new RemeshSettings();
            Assert.AreEqual("128 voxels", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Remesh, s));
            s.planarCap = true; Assert.AreEqual("128 voxels, closes holes", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Remesh, s));
            s.shell = true; Assert.AreEqual("128 voxels", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Remesh, s), "a two-sided shell leaves holes open");
            s.sourceShape = RemeshShape.BoundingBox; Assert.AreEqual("a box per part", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Remesh, s));
            Assert.AreEqual("as few triangles as the shape needs", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Simplify, s));
            s.simplify = false; Assert.AreEqual("off", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Simplify, s));
            Assert.AreEqual("2048 px, 8 px between islands", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Unwrap, s));
            s.bakeMode = RemeshBakeMode.Beauty; Assert.AreEqual("lit look", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Bake, s));
        }

        // A box has no search distance to draw: its bake looks straight in, by the search depth.
        [UnityTest]
        public IEnumerator TheSearchDistanceIsShownOnlyWhereTheBakeUsesIt()
        {
            var house = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var tool = new RemeshBakeTool(); var pipeline = Field<RemeshPipeline>(tool, "pipeline"); var settings = Field<RemeshSettings>(tool, "settings");
            string saved = JsonUtility.ToJson(settings);
            try
            {
                Quick(settings);
                tool.SetSource(house);
                var run = pipeline.Run(house, settings, RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Bake);
                while (!run.IsCompleted) yield return null;
                Assert.IsTrue(run.Result, pipeline.Status);
                float Shown()
                {
                    tool.GetUvContent(new System.Collections.Generic.List<MeshEntry>());
                    return Field<RemeshPreview.Data>(tool, "previewData").cageDistance;
                }
                Assert.AreEqual(0, Shown());
                settings.sourceShape = RemeshShape.LOD0;
                Assert.Greater(Shown(), 0);
            }
            finally
            {
                JsonUtility.FromJsonOverwrite(saved, settings);
                tool.OnWindowClosing();
                Object.DestroyImmediate(house);
            }
        }

        [Test]
        public void TextureWithoutAnOriginalNamesTheSliderThatHelps()
        {
            Assert.IsNull(RemeshBakeTool.MissedWords(0)); Assert.IsNull(RemeshBakeTool.EmptyWords(0));
            StringAssert.StartsWith("0.4% of the texture found no original (magenta).", RemeshBakeTool.MissedWords(.004));
            StringAssert.Contains("'Search distance'", RemeshBakeTool.MissedWords(.004));
            StringAssert.StartsWith("12% of the texture has nothing of the original behind it", RemeshBakeTool.EmptyWords(.12));
            StringAssert.Contains("'Search depth'", RemeshBakeTool.EmptyWords(.12));
        }

        [Test]
        public void TheStatusOfABakeSaysHowMuchFoundTheOriginal()
        {
            Assert.AreEqual("The whole texture found its original.", RemeshPipeline.FoundWords(1000, 0, 0, 0));
            Assert.AreEqual("The whole texture found its original. 5 pixels at edges found it in part.", RemeshPipeline.FoundWords(1000, 0, 5, 0));
            Assert.AreEqual("0.4% of the texture found no original (magenta).", RemeshPipeline.FoundWords(1000, 4, 0, 0));
            Assert.AreEqual("12% of the texture has nothing of the original behind it and takes the colour beside it.", RemeshPipeline.FoundWords(1000, 0, 0, 120));
        }

        [Test]
        public void ASaveThatFailedAfterTheOriginalWasReplacedSaysSo()
        {
            Assert.AreEqual("Not saved: no room.", RemeshBakeTool.SaveErrorWords(null, "no room."));
            string replaced = RemeshBakeTool.SaveErrorWords("Assets/Models/House.fbx", "Prefab save failed.");
            StringAssert.StartsWith("House.fbx is replaced by the new model already", replaced);
            StringAssert.Contains("Prefab save failed.", replaced);
            StringAssert.DoesNotContain("Not saved", replaced);
        }

        [Test]
        public void AModelWrittenOverItsOriginalIsPlacedAsTheOriginalStands()
        {
            var street = new GameObject("Street"); var original = new GameObject("House"); var saved = new GameObject("Saved");
            try
            {
                street.transform.localScale = Vector3.one * 2;
                original.transform.SetParent(street.transform);
                original.transform.localPosition = new Vector3(1, 2, 3);
                original.transform.localRotation = Quaternion.Euler(-90, 30, 0);
                original.transform.localScale = new Vector3(1, 3, .5f);
                RemeshBakeTool.PlaceAsOriginal(saved.transform, original.transform, replacedFbx: true);
                var corner = new Vector3(.3f, -.7f, 1.1f);
                Assert.Less(Vector3.Distance(original.transform.TransformPoint(corner), saved.transform.TransformPoint(corner)), 1e-4f);

                // A model of its own holds the rotation and scale it needs.
                saved.transform.localRotation = Quaternion.Euler(0, 45, 0); saved.transform.localScale = Vector3.one * 5; saved.transform.position = Vector3.zero;
                RemeshBakeTool.PlaceAsOriginal(saved.transform, original.transform, replacedFbx: false);
                Assert.AreEqual(original.transform.position, saved.transform.position);
                Assert.Less(Quaternion.Angle(Quaternion.Euler(0, 45, 0), saved.transform.rotation), .01f);
                Assert.AreEqual(Vector3.one * 5, saved.transform.localScale);
            }
            finally { Object.DestroyImmediate(street); Object.DestroyImmediate(saved); }
        }

        [Test]
        public void TheFolderSaidBeforeASaveIsTheOneTheSaveMakes()
        {
            string name = "MeshLabRemeshFolder-" + System.Guid.NewGuid().ToString("N"), folder = "Assets/" + name;
            try
            {
                AssetDatabase.CreateFolder("Assets", name);
                string first = RemeshExporter.FolderToBe(folder + "/House.fbx", null, "House");
                Assert.AreEqual(folder + "/remesh/House_Remesh", first);
                Assert.IsFalse(AssetDatabase.IsValidFolder(folder + "/remesh"), "saying it makes nothing");

                AssetDatabase.CreateFolder(folder, "remesh");
                AssetDatabase.CreateFolder(folder + "/remesh", "House_Remesh");
                string second = RemeshExporter.FolderToBe(folder + "/House.fbx", null, "House");
                Assert.AreNotEqual(first, second);
                Assert.AreEqual(second, AssetDatabase.GenerateUniqueAssetPath(first), "the number the save asks for");
                Assert.IsFalse(AssetDatabase.IsValidFolder(second));
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [TestCase(12.34f, "12.3 m")] [TestCase(1.25f, "1.25 m")] [TestCase(.078f, "7.8 cm")] [TestCase(.003f, "3 mm")]
        public void ALengthIsSaidInTheUnitItIsReadIn(float metres, string words) => Assert.AreEqual(words, RemeshBakeTool.Length(metres));

        [Test]
        public void FineTuningSaysChangedOnlyForItsOwnValues()
        {
            var s = new RemeshSettings { voxelResolution = 300, padding = 4, projectionDistance = .1f, maximumError = .1f };
            Assert.IsTrue(RemeshBakeTool.RemeshTuningIsDefault(s)); Assert.IsTrue(RemeshBakeTool.SimplifyTuningIsDefault(s));
            Assert.IsTrue(RemeshBakeTool.UnwrapTuningIsDefault(s)); Assert.IsTrue(RemeshBakeTool.BakeTuningIsDefault(s));
            s.trimToSource = false; Assert.IsFalse(RemeshBakeTool.RemeshTuningIsDefault(s));
            s.preserveFolds = false; Assert.IsFalse(RemeshBakeTool.SimplifyTuningIsDefault(s));
            s.chartRoundness = 0; Assert.IsFalse(RemeshBakeTool.UnwrapTuningIsDefault(s));
            s.dilationRadius = 0; Assert.IsFalse(RemeshBakeTool.BakeTuningIsDefault(s));
        }

        [Test]
        public void TheQuestionBeforeReplacingAFileCountsWhatGoes()
        {
            var root = new GameObject("SM_House"); var mesh = new Mesh { name = "Body" };
            void Node(string name, bool shape) { var go = new GameObject(name); go.transform.SetParent(root.transform); if (shape) go.AddComponent<MeshFilter>().sharedMesh = mesh; }
            try
            {
                foreach (string name in new[] { "SM_House_LOD0", "SM_House_LOD1", "SM_House_LOD2", "SM_House_LOD3", "SM_House_COL_Hull0", "SM_House_COL_Hull1" }) Node(name, true);
                foreach (string name in new[] { "Socket", "Pivot" }) Node(name, false);
                var gone = RemeshReplacement.Read(root.transform);
                Assert.AreEqual(1, gone.meshes); Assert.AreEqual(3, gone.lodLevels); Assert.AreEqual(2, gone.collisionMeshes); Assert.AreEqual(2, gone.otherObjects);
                gone.savedUv2 = true;
                Assert.AreEqual("This replaces the whole model with the one remeshed mesh. Removed from the file: 3 LOD levels, 2 collision meshes, 2 other objects, saved UV2. There is no Undo.",
                    gone.Words(1));
                Assert.AreEqual("replaced by 1 mesh; LODs and collision removed", gone.Row(1));
                Assert.AreEqual("This replaces the whole model with the 2 remeshed meshes, in place of its 7 meshes. There is no Undo.", new RemeshReplacement { meshes = 7 }.Words(2));
                Assert.AreEqual("replaced by 2 meshes", new RemeshReplacement { meshes = 7 }.Row(2));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void APartIsNumberedInTheListSoThatTwoOfOneNameAreTwoRows()
        {
            Assert.AreEqual("1  Wall", RemeshBakeTool.PartName(0, "Wall"));
            Assert.AreEqual("2  Wall", RemeshBakeTool.PartName(1, "Wall"));
            StringAssert.DoesNotContain("/", RemeshBakeTool.PartName(2, "Wall/Door"), "a slash opens a submenu");
        }
    }
}
