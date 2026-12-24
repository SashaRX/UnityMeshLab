// PrepareRecipesTests.cs — prepare recipes: the name and folder patterns, the first recipe a
// target's name or its model's matches, and the chain a recipe gives (Validate first): a step
// it turns off, or every step when no recipe matches, skipped with the reason.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PrepareRecipesTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        GameObject Root(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            return root;
        }

        [TestCase("SM_*", "SM_Bench", true)]
        [TestCase("SM_*", "sm_bench", true)]
        [TestCase("SM_*", "SK_Bench", false)]
        [TestCase("SM_*", "XSM_Bench", false)]
        [TestCase("SM_*; SK_*", "SK_Door", true)]
        [TestCase("SM_?ench", "SM_Bench", true)]
        [TestCase("SM_University_*", "SM_University_Bench_Straight _A", true)]
        [TestCase("", "Rock", true)]
        public void NameMatches_StarAnyRunQuestionOneCharacterCaseIgnored(string pattern, string name, bool expected)
            => Assert.AreEqual(expected, PrepareRecipes.NameMatches(pattern, name));

        [TestCase("", "Assets/Art", true)]
        [TestCase("Assets/Art", "Assets/Art", true)]
        [TestCase("Assets/Art", "Assets/Art/Props/Benches", true)]
        [TestCase("Assets/Art/", "Assets/Art/Props", true)]
        [TestCase("assets/art", "Assets/Art", true)]
        [TestCase("Assets/Art", "Assets/Artwork", false)]
        [TestCase("Assets/Art", "", false)]
        [TestCase("Assets/*/Props", "Assets/City/Props/Benches", true)]
        [TestCase("Assets/*/Props", "Assets/City/Old/Props", false)]
        [TestCase("Assets/**/Props", "Assets/City/Old/Props", true)]
        [TestCase("Assets/**/Props", "Assets/Props", true)]
        [TestCase("Assets/Env; Assets/Props", "Assets/Props/Crates", true)]
        [TestCase("Assets/Art/**", "Assets/Art", true)]
        [TestCase("Assets/Art/**", "Assets/Art/Props", true)]
        [TestCase("**", "Assets/Art", true)]
        public void FolderMatches_TheFolderOrOneUnderIt(string pattern, string folder, bool expected)
            => Assert.AreEqual(expected, PrepareRecipes.FolderMatches(pattern, folder));

        [Test]
        public void Match_TakesTheFirstRecipeTheNameOrItsModelMatches()
        {
            var walls = new PrepareRecipe { name = "Walls", namePattern = "SM_Wall*" };
            var props = new PrepareRecipe { name = "Props", namePattern = "SM_*", folderPattern = "Assets/Props" };
            var recipes = new[] { walls, props };
            var bench = new[]
            {
                new PrepareRecipes.Subject("the name", "Bench", "Assets/Prefabs"),
                new PrepareRecipes.Subject("its model", "SM_Bench", "Assets/Props/City"),
            };

            var (recipe, match) = PrepareRecipes.Match(bench, recipes);

            Assert.AreSame(props, recipe);
            Assert.AreEqual("Recipe 'Props': its model 'SM_Bench' in 'Assets/Props/City' matches 'SM_*' in 'Assets/Props'", match);
            Assert.AreSame(walls, PrepareRecipes.Match(new[] { new PrepareRecipes.Subject("the name", "SM_Wall_A", "Assets/Props") }, recipes).recipe,
                "of two that match, the first");
        }

        [Test]
        public void Match_SaysWhatMatchesNoRecipe()
        {
            var (recipe, match) = PrepareRecipes.Match(new[] { new PrepareRecipes.Subject("the name", "Rock", "Assets/Env") },
                new[] { PrepareRecipe.StaticMeshes() });

            Assert.IsNull(recipe);
            StringAssert.StartsWith("No recipe: the name 'Rock' in 'Assets/Env' matches no recipe", match);
        }

        [Test]
        public void Chain_SkipsTheStepsTheRecipeTurnsOffAndTheReportNamesTheRecipe()
        {
            var root = Root("SM_Bench");
            var target = PrepareTarget.ForSceneObject(root);
            var recipe = new PrepareRecipe { name = "Bench only", materials = false, colliderSurfaces = false };

            var chain = PrepareRecipes.Chain(target, new[] { recipe });
            var result = PrepareRunner.Preview(target, chain);

            Assert.AreSame(recipe, chain.Recipe);
            CollectionAssert.AreEqual(new[] { ValidateStep.StepName, FixStep.StepName, PresetStep.StepName, MaterialStep.StepName, LodStep.StepName, Uv2Step.StepName, CollisionStep.StepName, ColliderStep.StepName, PrefabStep.StepName },
                result.Steps.Select(s => s.Step.Name));
            Assert.AreEqual("off in the recipe 'Bench only'", result.Steps[4].Skipped, "LOD is off until a recipe turns it on: " + result);
            Assert.AreEqual("off in the recipe 'Bench only'", result.Steps[5].Skipped, "UV2 is off until a recipe turns it on: " + result);
            Assert.AreEqual("off in the recipe 'Bench only'", result.Steps[6].Skipped, "Collision is off until a recipe turns it on: " + result);
            Assert.IsNull(result.Steps[0].Skipped, "Validate checks a scene object");
            StringAssert.Contains("not made from a model", result.Steps[1].Skipped, "there is no file to fix");
            StringAssert.Contains("not made from a model", result.Steps[2].Skipped, "the preset is a model's: this object is made from none");
            Assert.AreEqual("off in the recipe 'Bench only'", result.Steps[3].Skipped, result.ToString());
            Assert.IsNull(result.Steps[7].Skipped, "Colliders acts on a scene object");
            StringAssert.Contains("Recipe 'Bench only': the name 'SM_Bench'", result.ToString());
            StringAssert.Contains("matches 'SM_*'", result.ToString());
        }

        [Test]
        public void Chain_WithNoRecipeSkipsEveryStepAndChangesNothing()
        {
            var root = Root("Rock");
            var target = PrepareTarget.ForSceneObject(root);

            var chain = PrepareRecipes.Chain(target, new[] { PrepareRecipe.StaticMeshes() });
            var result = PrepareRunner.Apply(target, chain);

            Assert.IsNull(chain.Recipe);
            Assert.AreEqual(PrepareRecipe.StaticMeshes().Steps().Count, result.Steps.Count, "every step of the chain, each skipped");
            Assert.IsTrue(result.Steps.All(s => s.Skipped == "no recipe matches 'Rock'"), result.ToString());
            Assert.IsFalse(result.Changes, result.ToString());
            StringAssert.Contains("No recipe: the name 'Rock'", result.ToString());
            StringAssert.Contains("matches no recipe", result.ToString());
        }

        [Test]
        public void Without_SkipsTheStepsLeftOutOfThisRunAndKeepsTheRecipe()
        {
            var recipe = new PrepareRecipe { name = "Bench only", materials = false, colliderSurfaces = false };
            var chain = PrepareRecipes.Chain(PrepareTarget.ForSceneObject(Root("SM_Bench")), new[] { recipe });

            var run = chain.Without(new[] { ColliderStep.StepName, MaterialStep.StepName }, "off for this run");

            Assert.AreSame(recipe, run.Recipe);
            Assert.AreEqual(chain.Match, run.Match);
            Assert.IsNotInstanceOf<SkippedStep>(run.Steps[0], "Validate runs");
            Assert.AreEqual("off in the recipe 'Bench only'", ((SkippedStep)run.Steps[3]).Reason, "a step the recipe turns off keeps its reason");
            var colliders = run.Steps.OfType<SkippedStep>().Single(step => step.Step is ColliderStep);
            Assert.AreEqual("off for this run", colliders.Reason);
            Assert.AreSame(chain, chain.Without(new string[0], "off for this run"), "nothing left out: the same chain");
        }

        [Test]
        public void ARecipeWithNeitherNameNorFolder_TakesNoModel()
        {
            var empty = new PrepareRecipe { namePattern = "", folderPattern = " " };
            Assert.IsTrue(empty.TakesNothing);
            Assert.IsFalse(empty.Matches("SM_Bench", "Assets/Props"));
            StringAssert.Contains("no model", empty.Patterns());

            Assert.IsTrue(new PrepareRecipe { namePattern = "*" }.Matches("Rock", "Assets"), "* alone takes every name");
            Assert.IsTrue(new PrepareRecipe { namePattern = "", folderPattern = "Assets/Props" }.Matches("Rock", "Assets/Props/City"), "a folder alone takes every name in it");
        }

        [Test]
        public void TheModelsOfAProject_AreCountedForTheFirstRecipeThatTakesThem()
        {
            var recipes = new List<PrepareRecipe>
            {
                new PrepareRecipe { namePattern = "SM_*" },
                new PrepareRecipe { namePattern = "*", folderPattern = "Assets/Props" },
                new PrepareRecipe { namePattern = "" },
            };
            var paths = new[] { "Assets/Props/SM_Crate.fbx", "Assets/Props/Rock.FBX", "Assets/SM_Bench.fbx", "Assets/Props/Rock.png", "Assets/Tree.obj" };

            var count = PrepareRecipeCount.Of(paths, recipes);

            Assert.AreEqual(2, count.Taken(0));
            Assert.AreEqual(1, count.Taken(1), "SM_Crate went to the recipe before it");
            Assert.AreEqual(0, count.Taken(2));
            Assert.AreEqual("Takes 2 models, SM_Crate the first.", count.Words(0));
            Assert.AreEqual("Takes 1 model, Rock.", count.Words(1));
            Assert.AreEqual("Takes no model of this project.", count.Words(2));
            Assert.IsTrue(count.IsOf(recipes));
            recipes[1].folderPattern = "Assets/Env";
            Assert.IsFalse(count.IsOf(recipes), "a changed recipe is to be counted again");
        }

        [Test]
        public void TurnOn_IsWhatTheChainThenRuns()
        {
            var recipe = new PrepareRecipe { colliderSurfaces = false };
            foreach (string step in recipe.Steps().Select(s => s.Name).ToList())
            {
                recipe.Turn(step, false);
                Assert.IsFalse(recipe.Has(step), step);
                Assert.IsInstanceOf<SkippedStep>(recipe.Steps().Single(s => s.Name == step), step);
                recipe.Turn(step, true);
                Assert.IsTrue(recipe.Has(step), step);
                Assert.IsNotInstanceOf<SkippedStep>(recipe.Steps().Single(s => s.Name == step), step);
            }
        }

        [Test]
        public void TheStartingRecipe_StopsOnWhatBreaksAModel_AndLeavesWhatAnArtistMayStillNeed()
        {
            var recipe = PrepareRecipe.StaticMeshes();
            var requirements = recipe.requirements;

            Assert.AreEqual(RequirementLevel.Error, requirements.finiteValues);
            Assert.AreEqual(RequirementLevel.Error, requirements.vertexLimit);
            Assert.AreEqual(RequirementLevel.Warning, requirements.fileUnits, "an FBX in centimetres imports at the right size");
            Assert.AreEqual(RequirementLevel.Warning, requirements.smoothingGroups);
            Assert.AreEqual(RequirementLevel.Warning, requirements.MissingLightmapUv);
            Assert.AreEqual(FbxSceneFaults.None, recipe.fixScene & (FbxSceneFaults.HiddenObjects | FbxSceneFaults.Animation));
        }

        [Test]
        public void Requirements_HaveARowPerCheck_WithItsHintAndItsLimits()
        {
            var requirements = new ModelRequirements();
            var fields = typeof(ModelRequirements).GetFields().Where(f => f.FieldType == typeof(RequirementLevel)).ToList();
            foreach (var row in ModelRequirements.Rows)
            {
                Assert.IsTrue(PrepareHelp.TryGet(row.Check, out _), row.Check + " has no hint");
                foreach (var level in new[] { RequirementLevel.Error, RequirementLevel.Off, RequirementLevel.Warning })
                {
                    row.Set(requirements, level);
                    Assert.AreEqual(level, row.Get(requirements), row.Check);
                }
                foreach (var limit in row.Limits)
                {
                    limit.Set(requirements, 12f);
                    Assert.AreEqual(12f, limit.Get(requirements), 1e-3f, row.Check + ", " + limit.Label);
                }
            }
            foreach (var field in fields) Assert.AreEqual(RequirementLevel.Warning, field.GetValue(requirements), field.Name + " has no row");
        }

        [Test]
        public void AFindingsName_IsThatOfItsRow_AndOfNoOther()
        {
            CollectionAssert.AllItemsAreUnique(ModelRequirements.Rows.Select(row => row.Check));
            // What the guide points at is found by its words without their numbers and what stands in brackets.
            CollectionAssert.AllItemsAreUnique(ModelRequirements.Rows.Select(row => UiLandmarks.Key(row.Check)));

            // A LOD with too many triangles kept is not one with none taken off: each error leads to its own row.
            var requirements = new ModelRequirements { lodReduction = RequirementLevel.Error, lodRatio = RequirementLevel.Error };
            var report = new PrepareReport("Bench");
            ModelLodChecks.CheckLods(new[] { ("Seat_LOD0", 1000), ("Seat_LOD1", 950), ("Back_LOD0", 100), ("Back_LOD1", 100) }, requirements, report);
            var kept = ModelRequirements.RowOf(report.Lines.Single(l => l.subject == "'Seat'").check);
            var same = ModelRequirements.RowOf(report.Lines.Single(l => l.subject == "'Back'").check);

            kept.Set(requirements, RequirementLevel.Off);
            Assert.AreEqual(RequirementLevel.Off, requirements.lodRatio);
            Assert.AreEqual(RequirementLevel.Error, requirements.lodReduction);
            same.Set(requirements, RequirementLevel.Warning);
            Assert.AreEqual(RequirementLevel.Warning, requirements.lodReduction);
            Assert.IsNull(ModelRequirements.RowOf("a mesh that could not be read"));
        }

        [Test]
        public void ARecipeOfTheirOwn_IsACopyBeforeTheGeneralOne_ForThatFolderAlone()
        {
            var walls = new PrepareRecipe { name = "Walls", namePattern = "SM_Wall*" };
            var general = new PrepareRecipe { lods = true, lodCount = 2 };
            general.requirements.maxLodRatio = .5f;
            var recipes = new List<PrepareRecipe> { walls, general };

            var own = PrepareRecipes.AddOwn(recipes, "Assets/Props/Doors", general);

            CollectionAssert.AreEqual(new[] { walls, own, general }, recipes);
            Assert.AreEqual("Doors", own.name);
            Assert.AreEqual("SM_*", own.namePattern);
            Assert.AreEqual("Assets/Props/Doors", own.folderPattern);
            Assert.IsTrue(own.lods && own.prefabStatic);
            Assert.AreEqual(2, own.lodCount);
            Assert.AreEqual(.5f, own.requirements.maxLodRatio, 1e-6f);
            own.requirements.maxLodRatio = .9f;
            own.prefabStatic = false;
            Assert.AreEqual(.5f, general.requirements.maxLodRatio, 1e-6f, "the general recipe keeps its own requirements");
            Assert.IsTrue(general.prefabStatic);

            Assert.AreSame(own, PrepareRecipes.Match(new[] { new PrepareRecipes.Subject("the name", "SM_Door", "Assets/Props/Doors") }, recipes).recipe);
            Assert.AreSame(general, PrepareRecipes.Match(new[] { new PrepareRecipes.Subject("the name", "SM_Bench", "Assets/Props") }, recipes).recipe);
        }

        [Test]
        public void AFoldersOwnRecipe_IsOfferedOnlyWhereItWouldTakeTheModel()
        {
            var general = new PrepareRecipe();
            PrepareRecipes.Subject Named(string name, string folder) => new PrepareRecipes.Subject("the name", name, folder);

            Assert.AreEqual("Assets/Doors", PrepareRecipes.OwnFolder(general, "Assets/Doors", new[] { Named("SM_Door", "Assets/Doors") }));
            Assert.IsNull(PrepareRecipes.OwnFolder(null, "Assets/Doors", new[] { Named("SM_Door", "Assets/Doors") }), "no recipe takes it");
            Assert.IsNull(PrepareRecipes.OwnFolder(new PrepareRecipe { folderPattern = "Assets/Doors" }, "Assets/Doors", new[] { Named("SM_Door", "Assets/Doors") }), "it has one");
            Assert.IsNull(PrepareRecipes.OwnFolder(general, "Assets", new[] { Named("SM_Door", "Assets") }), "that is the whole project");
            Assert.IsNull(PrepareRecipes.OwnFolder(general, "", new[] { Named("SM_Door", "") }), "a scene object made from no model");
            Assert.IsNull(PrepareRecipes.OwnFolder(general, "Assets/Doors", new[] { Named("SM_Door", "Assets/Scenes"), Named("Door", "Assets/Doors") }),
                "the recipe takes the object by its own name, and the model in the folder has another");
        }

        [Test]
        public void ARecipeOfTheirOwn_IsForEveryModelSelectedOrIsNotMade()
        {
            var general = new PrepareRecipe();
            (PrepareRecipe, string, IReadOnlyList<PrepareRecipes.Subject>) Model(PrepareRecipe recipe, string folder) =>
                (recipe, folder, new[] { new PrepareRecipes.Subject("the name", "SM_Door", folder) });

            Assert.AreEqual((general, "Assets/Doors", (string)null), PrepareRecipes.OwnForAll(new[] { Model(general, "Assets/Doors"), Model(general, "Assets/Doors") }));
            Assert.AreEqual((general, "Assets/Doors", (string)null), PrepareRecipes.OwnForAll(new[] { Model(general, "Assets/Doors/Old"), Model(general, "Assets/Doors") }),
                "the folder that holds both, whichever model comes first");
            Assert.AreEqual((general, (string)null, PrepareRecipes.SeveralFolders), PrepareRecipes.OwnForAll(new[] { Model(general, "Assets/Doors"), Model(general, "Assets/Props") }));
            Assert.AreEqual((general, (string)null, PrepareRecipes.SeveralRecipes),
                PrepareRecipes.OwnForAll(new[] { Model(new PrepareRecipe { folderPattern = "Assets/Props" }, "Assets/Props"), Model(general, "Assets/Doors") }));
            Assert.AreEqual(((PrepareRecipe)null, (string)null, (string)null), PrepareRecipes.OwnForAll(new[] { Model(general, "Assets") }), "the whole project is no folder of its own");
        }

        [Test]
        public void Settings_KeepWhatARecipeWithoutANameTook_AndTheLevelOfAMissingLightmapUv()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            JsonUtility.FromJsonOverwrite("{\"recipesVersion\":5}", settings);
            var recipe = settings.recipes[0];
            recipe.namePattern = "";
            recipe.requirements = new ModelRequirements { channels = RequirementLevel.Error, fileUnits = RequirementLevel.Error };

            Assert.IsTrue(settings.MigrateRecipes());

            Assert.IsTrue(recipe.Matches("Rock", "Assets"), "it took every model before");
            Assert.AreEqual(RequirementLevel.Error, recipe.requirements.MissingLightmapUv, "a missing lightmap UV was one of the channels");
            Assert.AreEqual(RequirementLevel.Error, recipe.requirements.fileUnits, "a choice saved stays");
        }

        [Test]
        public void Settings_MoveTheImporterPresetSetBeforeRecipesIntoTheRecipe()
        {
            var host = Root("Host");
            var preset = new UnityEditor.Presets.Preset(host.transform);
            owned.Add(preset);
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            settings.importerPreset = preset;
            settings.presetLodScreenPercentages = true;

            Assert.IsTrue(settings.MoveLegacyPreset());

            Assert.AreSame(preset, settings.recipes[0].importerPreset, "the default recipe takes it");
            Assert.IsTrue(settings.recipes[0].presetLodScreenPercentages);
            Assert.IsNull(settings.importerPreset, "the old setting is cleared");
            Assert.IsFalse(settings.MoveLegacyPreset(), "nothing left to move");
        }

        [Test]
        public void Settings_GiveARecipeFromBeforeValidateTheStepOnce()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            var recipe = settings.recipes[0];
            recipe.validate = false;                         // as a recipe saved before the field loads
            recipe.requirements = new ModelRequirements { channels = RequirementLevel.Off };

            Assert.IsTrue(settings.MigrateRecipes());

            Assert.IsTrue(recipe.validate, "Validate on, as in a new recipe");
            Assert.AreEqual(RequirementLevel.Error, recipe.requirements.channels, "the default requirements");
            recipe.validate = false;
            Assert.IsFalse(settings.MigrateRecipes(), "once only");
            Assert.IsFalse(recipe.validate, "a later choice is kept");
        }

        [Test]
        public void Prefab_GivesASceneObjectThePrefabsNameAndMarksItStatic()
        {
            var root = Root("SM_Old Bench");
            var child = new GameObject("Seat_LOD0");
            child.transform.SetParent(root.transform, false);
            // One flag makes isStatic true; Static is every flag.
            UnityEditor.GameObjectUtility.SetStaticEditorFlags(child, UnityEditor.StaticEditorFlags.BatchingStatic);
            var target = PrepareTarget.ForSceneObject(root);

            var plan = PrepareRunner.Preview(target, new IPrepareStep[] { new PrefabStep(true) });
            Assert.AreEqual("SM_Old Bench", root.name, "a preview changes nothing");
            Assert.AreEqual(2, plan.Steps.Single().Report.Count(PrepareLevel.Changed), plan.ToString());

            var result = PrepareRunner.Apply(target, new IPrepareStep[] { new PrefabStep(true) });

            Assert.IsTrue(result.Applied, result.ToString());
            Assert.AreEqual("Old_Bench", root.name, "no class prefix, spaces as underscores");
            foreach (var go in new[] { root, child })
                Assert.AreEqual(PrefabStep.AllStatic, UnityEditor.GameObjectUtility.GetStaticEditorFlags(go) & PrefabStep.AllStatic,
                    $"{go.name}: every flag, on the whole hierarchy, a partly static object too");
            Assert.AreNotEqual((UnityEditor.StaticEditorFlags)0, PrefabStep.AllStatic & UnityEditor.StaticEditorFlags.ContributeGI);
            Assert.IsFalse(PrepareRunner.Apply(target, new IPrepareStep[] { new PrefabStep(true) }).Changes, "a second run changes nothing");
        }

        [Test]
        public void Prefab_GivesEachLodGroupTheListedComponentsOnce()
        {
            var root = Root("Bench");
            var plain = Root("Crate");
            root.AddComponent<LODGroup>();
            var names = new[] { typeof(PrepareTestSurface).FullName, "No.Such.Type" };

            var result = PrepareRunner.Apply(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { new PrefabStep(false, names) });

            Assert.IsNotNull(root.GetComponent<PrepareTestSurface>(), result.ToString());
            var missing = result.Steps.Single().Report.Lines.Single(l => l.level == PrepareLevel.Warning);
            StringAssert.Contains("no component type 'No.Such.Type'", missing.message);
            Assert.IsFalse(PrepareRunner.Apply(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { new PrefabStep(false, names) }).Changes, "a second run adds nothing");
            Assert.AreEqual(1, root.GetComponents<PrepareTestSurface>().Length);

            Assert.IsFalse(PrepareRunner.Apply(PrepareTarget.ForSceneObject(plain), new IPrepareStep[] { new PrefabStep(false, names) }).Changes, "no LODs, no component");
            Assert.IsNull(plain.GetComponent<PrepareTestSurface>());
        }

        [Test]
        public void Prefab_LeavesTheStaticFlagsWhenTheRecipeDoesNotAsk()
        {
            var root = Root("Bench");

            var result = PrepareRunner.Apply(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { new PrefabStep() });

            Assert.IsFalse(result.Changes, result.ToString());
            Assert.IsFalse(root.isStatic);
        }

        [Test]
        public void Settings_GiveARecipeFromBeforeSceneCleanupWhatANewOneTakesOut_AndKeepItsOtherChoices()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            JsonUtility.FromJsonOverwrite("{\"recipesVersion\":4}", settings);
            var recipe = settings.recipes[0];
            recipe.fixScene = FbxSceneFaults.None;           // as a recipe saved before the field loads
            recipe.prefabLodComponents = false;              // a choice made after version 4

            Assert.IsTrue(settings.MigrateRecipes());

            Assert.AreEqual(PrepareRecipe.DefaultCleanup, recipe.fixScene);
            Assert.AreEqual(FbxSceneFaults.None, recipe.fixScene & (FbxSceneFaults.HiddenObjects | FbxSceneFaults.Animation), "nobody asked for these to be taken out");
            Assert.IsFalse(recipe.prefabLodComponents, "a later choice is kept");
            Assert.AreEqual(PrepareRecipe.DefaultCleanup, ((FixStep)recipe.Steps()[1]).Scene);
        }

        [Test]
        public void Settings_GiveARecipeFromBeforeTheConversionToMetresTheConversionOnce()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            JsonUtility.FromJsonOverwrite("{\"recipesVersion\":6}", settings);
            var recipe = settings.recipes[0];
            recipe.fixUnits = false;                         // as a recipe saved before the field loads

            Assert.IsTrue(settings.MigrateRecipes());

            Assert.IsTrue(((FixStep)recipe.Steps()[1]).Metres);
            recipe.fixUnits = false;
            Assert.IsFalse(settings.MigrateRecipes(), "once only");
            Assert.IsFalse(((FixStep)recipe.Steps()[1]).Metres, "a later choice is kept");
        }

        [Test]
        public void SettingsFromBeforeRecipes_StartWithTheRecipeANewProjectHas()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            JsonUtility.FromJsonOverwrite("{\"atlasResolution\":512}", settings);

            settings.MigrateRecipes();

            Assert.AreEqual(1, settings.recipes.Count);
            Assert.AreEqual(JsonUtility.ToJson(PrepareRecipe.StaticMeshes()), JsonUtility.ToJson(settings.recipes[0]));
        }

        [Test]
        public void Settings_GiveARecipeFromBeforeFixTheStepOnce()
        {
            var settings = ScriptableObject.CreateInstance<MeshLabProjectSettings>();
            owned.Add(settings);
            var recipe = settings.recipes[0];
            recipe.fix = false;                              // as a recipe saved before the field loads
            recipe.fixLightmapClamp = 0f;
            recipe.prefabStatic = false;
            recipe.prefabLodComponents = false;

            Assert.IsTrue(settings.MigrateRecipes());

            Assert.IsTrue(recipe.fix, "Fix on, as in a new recipe");
            Assert.AreEqual(FixStep.DefaultMaxClamp, recipe.fixLightmapClamp);
            Assert.IsTrue(recipe.prefabStatic, "the Prefab step's Static on, as in a new recipe");
            Assert.IsTrue(recipe.prefabLodComponents, "and its LOD components");
            recipe.fix = false;
            Assert.IsFalse(settings.MigrateRecipes(), "once only");
            Assert.IsFalse(recipe.fix, "a later choice is kept");
        }

        [Test]
        public void Batch_ReadsItsArguments()
        {
            var options = PrepareBatch.Parse(new[] { "Unity", "-batchmode", "-PREPAREFOLDERS", "Assets/Art; Assets/Props/", "-preparePreview", "-prepareReport", "out.txt" });

            CollectionAssert.AreEqual(new[] { "Assets/Art", "Assets/Props" }, options.folders);
            Assert.IsTrue(options.preview);
            Assert.AreEqual("out.txt", options.report);

            var none = PrepareBatch.Parse(new[] { "Unity", "-prepareFolders" });
            CollectionAssert.AreEqual(new[] { "Assets" }, none.folders, "no folders given: the whole project");
            Assert.IsFalse(none.preview);
            Assert.IsNull(none.report);
            Assert.IsFalse(new PrepareRecipe().runOnImport, "a recipe never runs on import unless asked");
        }

        [Test]
        public void Steps_CarryTheRecipesSettings()
        {
            var recipe = new PrepareRecipe { colliderSurfaces = false, colliderFallbackLod = 1 };

            var steps = recipe.Steps();

            Assert.IsInstanceOf<ValidateStep>(steps[0]);
            Assert.IsInstanceOf<FixStep>(steps[1]);
            Assert.IsInstanceOf<PresetStep>(steps[2]);
            Assert.IsInstanceOf<MaterialStep>(steps[3]);
            Assert.IsInstanceOf<SkippedStep>(steps[4], "LOD writes the model's file: off until it is turned on");
            Assert.AreEqual(LodStep.StepName, steps[4].Name);
            Assert.IsInstanceOf<SkippedStep>(steps[5], "UV2 changes what the model imports: off until it is turned on");
            Assert.AreEqual(Uv2Step.StepName, steps[5].Name);
            Assert.IsInstanceOf<SkippedStep>(steps[6], "Collision writes the model's file: off until it is turned on");
            Assert.AreEqual(CollisionStep.StepName, steps[6].Name);
            Assert.AreEqual(1, ((ColliderStep)steps[7]).FallbackLod);
            Assert.IsInstanceOf<PrefabStep>(steps[8]);
            Assert.IsInstanceOf<LodStep>(new PrepareRecipe { lods = true, lodCount = 3 }.Steps()[4]);
            Assert.IsInstanceOf<Uv2Step>(new PrepareRecipe { uv2 = true }.Steps()[5]);
            Assert.IsInstanceOf<CollisionStep>(new PrepareRecipe { collision = true, collisionKind = "Dynamic Prop" }.Steps()[6]);
            Assert.IsInstanceOf<SkippedStep>(new PrepareRecipe { validate = false }.Steps()[0], "Validate can be turned off");
        }
    }
}
