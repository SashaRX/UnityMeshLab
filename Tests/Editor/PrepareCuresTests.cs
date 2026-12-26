// PrepareCuresTests.cs — which of Validate's errors a planned step may cure, so that Apply waits for it: Fix cures what
// it says it fixes and what its Scene Cleanup takes out, Preset what an import setting decides, UV2 a lightmap UV; an
// error nothing cures stops Apply before the model is written. And which files an Apply writes, in words.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareCuresTests
    {
        readonly List<GameObject> owned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            FbxOverwritePrompt.Answer = null;
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        // A step of the chain, by name, that plans or makes these changes.
        sealed class Named : IImporterStep
        {
            internal Named(string name) { Name = name; }
            public string Name { get; }
            public string Purpose => "a test's";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) { }
            public void Apply(PrepareContext context, PrepareReport report) { }
        }

        static PrepareStepResult Step(string name, bool made, params (string subject, string check)[] changes)
        {
            var report = new PrepareReport("Bench");
            foreach (var (subject, check) in changes) report.Add(PrepareLevel.Changed, subject, check, "changed");
            return new PrepareStepResult(new Named(name), null, report, made: made);
        }

        static PrepareLine Error(string check, string subject = "'Seat'", string message = "found")
            => new PrepareLine(PrepareLevel.Error, subject, check, message);

        [Test]
        public void Fix_CuresTheCheckItFixesOnThatMesh_AndWhatItsCleanupTakesOut()
        {
            var clamp = Step(FixStep.StepName, false, ("'Seat'", ModelRequirements.LightmapUvCheck));
            Assert.IsTrue(PrepareCures.May(clamp, Error(ModelRequirements.LightmapUvCheck)));
            Assert.IsFalse(PrepareCures.May(clamp, Error(ModelRequirements.LightmapUvCheck, "'Back'")), "another mesh");
            Assert.IsFalse(PrepareCures.May(clamp, Error(ModelRequirements.UnitsCheck, "'Assets/Bench.fbx'")), "another check");
            var bobs = Step(FixStep.StepName, false, ("'Bob's Seat'", ModelRequirements.LightmapUvCheck));
            Assert.IsTrue(PrepareCures.May(bobs, Error(ModelRequirements.LightmapUvCheck, "'Bench/Bob's Seat'")), "a name with an apostrophe in it");
            Assert.IsFalse(PrepareCures.May(bobs, Error(ModelRequirements.LightmapUvCheck, "'Bench/Bob's Back'")), "and another of that kind");

            var metres = Step(FixStep.StepName, false, ("'Assets/Bench.fbx'", ModelRequirements.UnitsCheck));
            Assert.IsTrue(PrepareCures.May(metres, Error(ModelRequirements.UnitsCheck, "Assets/Bench.fbx")), "the file it converts, as Validate names it");
            Assert.IsFalse(PrepareCures.May(metres, Error(ModelRequirements.ImportScaleCheck, "Assets/Bench.fbx")));

            var cleanup = Step(FixStep.StepName, false, ("'Helper'", FbxSceneCleanup.HiddenCheck));
            Assert.IsTrue(PrepareCures.May(cleanup, Error(ModelRequirements.FiniteValuesCheck, "'Helper/Box'")), "a mesh under the object that goes");
            Assert.IsFalse(PrepareCures.May(cleanup, Error(ModelRequirements.FiniteValuesCheck, "'Seat'")), "a mesh that stays");
        }

        [Test]
        public void PresetAndUv2_CureWhatTheImportDecides_AndNothingOfTheFile()
        {
            var preset = Step(PresetStep.StepName, false, ("'Assets/Bench.fbx'", "Importer preset"));
            Assert.IsTrue(PrepareCures.May(preset, Error(ModelRequirements.ImportScaleCheck)));
            Assert.IsFalse(PrepareCures.May(preset, Error(ModelRequirements.UnitsCheck)), "the file's own units");
            Assert.IsFalse(PrepareCures.May(preset, Error(ModelRequirements.LodTrianglesCheck)));

            var uv2 = Step(Uv2Step.StepName, false, ("'Assets/Bench.fbx'", "UV2"));
            Assert.IsTrue(PrepareCures.May(uv2, Error(ModelRequirements.NoLightmapUvCheck)));
            Assert.IsFalse(PrepareCures.May(uv2, Error(ModelRequirements.ChannelsCheck)));

            var lods = Step(LodStep.StepName, false, ("'Assets/Bench.fbx'", "LODs"));
            Assert.IsFalse(PrepareCures.May(lods, Error(ModelRequirements.LodTrianglesCheck)), "it acts only on a model without LODs");
        }

        [Test]
        public void EveryErrorHasToBeCured_ForApplyToWait()
        {
            var clamp = Step(FixStep.StepName, false, ("'Seat'", ModelRequirements.LightmapUvCheck));
            var report = new PrepareReport("Bench");
            report.Add(PrepareLevel.Error, "'Seat'", ModelRequirements.LightmapUvCheck, "outside");
            Assert.IsTrue(PrepareCures.All(report, new[] { clamp }));
            report.Add(PrepareLevel.Error, "'Assets/Bench.fbx'", ModelRequirements.UnitsCheck, "centimetres");
            Assert.IsFalse(PrepareCures.All(report, new[] { clamp }));
        }

        [Test]
        public void WhatWasChangedInTheModel_IsNamedByItsFiles_AndOnlyWhenItWasMade()
        {
            var fix = Step(FixStep.StepName, true, ("'Seat'", ModelRequirements.LightmapUvCheck));
            var preset = Step(PresetStep.StepName, true, ("'Assets/Bench.fbx'", "Importer preset"));

            Assert.AreEqual("the model's FBX was changed", PrepareWrites.ModelParts(new[] { fix }));
            Assert.AreEqual("the model's import settings were changed", PrepareWrites.ModelParts(new[] { preset }));
            Assert.AreEqual("the model's FBX and import settings were changed", PrepareWrites.ModelParts(new[] { preset, fix }));
            Assert.IsNull(PrepareWrites.ModelParts(new[] { fix.NotMade() }), "planned only");
            Assert.IsNull(PrepareWrites.ModelParts(new[] { Step(FixStep.StepName, true) }), "nothing to change");
        }

        [Test]
        public void TheWrites_SayWhatUndoDoesNotTakeBack()
        {
            var root = new GameObject("Bench");
            owned.Add(root);
            var target = PrepareTarget.ForSceneObject(root);
            var planned = PrepareRunner.Preview(target, new IPrepareStep[] { new PrefabStep(true) });

            Assert.AreEqual("Changes 1 object in the scene; Undo takes it back.", PrepareWrites.Of(new[] { planned }).Words());
            Assert.AreEqual("Nothing to write: everything is as the recipe wants it.", PrepareWrites.Of(new PrepareResult[0]).Words());
            var twin = new GameObject("Bench");
            owned.Add(twin);
            var both = PrepareWrites.Of(new[] { planned, PrepareRunner.Preview(PrepareTarget.ForSceneObject(twin), new IPrepareStep[] { new PrefabStep(true) }) });
            Assert.AreEqual("Changes 2 objects in the scene; Undo takes it back.", both.Words(), "two objects of one path are two");
            Assert.AreEqual("scene:Bench (2 objects of this path)", PrepareAnswers.ObjectsOf(both).Single());

            var writes = new PrepareWrites();
            writes.fbx["Assets/A.fbx"] = new List<string> { FixStep.StepName, LodStep.StepName };
            writes.fbx["Assets/B.fbx"] = new List<string> { CollisionStep.StepName };
            writes.prefabs.Add("Assets/A.prefab");
            Assert.AreEqual("Writes 2 FBX files and 1 prefab. No Undo.", writes.Words());
            Assert.AreEqual("1 prefab", writes.BesideTheFbx());
            // "the import settings of 1 model and 1 prefab" would read as the settings of both.
            writes.settings.Add("Assets/A.fbx");
            Assert.AreEqual("Writes 2 FBX files, 1 prefab and the import settings of 1 model. No Undo.", writes.Words());
            Assert.AreEqual("1 prefab and the import settings of 1 model", writes.BesideTheFbx());
            Assert.AreEqual("repaired and cleaned up, LODs added", writes.FbxChanges("Assets/A.fbx"));
            Assert.AreEqual("Apply would write nothing: errors stop it.", new PrepareWrites { stopped = 1 }.Words());
        }

        [Test]
        public void WhatAStepWritesBesideTheModel_AndWhatFollowsIt_IsAmongTheWrites()
        {
            string folder = "Assets/__MeshLabWrites_" + System.Guid.NewGuid().ToString("N"), path = folder + "/SM_A.obj", prefab = folder + "/A.prefab";
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
                File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 0 1\nf 1//1 2//1 3//1\n");
                AssetDatabase.ImportAsset(path);
                var target = PrepareTarget.ForAsset(path);
                // The prefab is there and has nothing to change yet: its steps look at the model once more after it changed.
                PrepareWrites Of(string step) => PrepareWrites.Of(new[]
                {
                    new PrepareResult(target, new List<PrepareStepResult> { Step(step, false, ("'A'", step)), new PrepareStepResult(new PrefabStep(), null, new PrepareReport("A")) }, false),
                });
                var sidecar = ModelUv2.Kept ? new[] { SidecarStore.PathFor(path) } : new string[0];

                var uv = Of(Uv2Step.StepName);
                CollectionAssert.AreEqual(new[] { path }, uv.settings, "the import settings a lightmap UV needs");
                CollectionAssert.AreEqual(sidecar, uv.sidecars, "none is written while sidecars are off");
                Assert.AreEqual("Writes 1 lightmap UV and the import settings of 1 model. No Undo.", uv.Words());
                CollectionAssert.AreEqual(new[] { target }, uv.following);
                CollectionAssert.AreEquivalent(sidecar.Concat(new[] { path, prefab }), PrepareAnswers.FilesOf(uv).Keys);

                var collision = Of(CollisionStep.StepName);
                CollectionAssert.AreEqual(sidecar, collision.sidecars);
                Assert.AreEqual("Writes 1 FBX file. No Undo.", collision.Words());
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void AnApplyThatReplacesNoFbx_AsksNothing()
        {
            var root = new GameObject("Bench");
            owned.Add(root);
            bool asked = false;
            FbxOverwritePrompt.Answer = _ => { asked = true; return null; };
            var targets = new[] { (PrepareTarget.ForSceneObject(root), new PrepareChain(null, "none", new IPrepareStep[0])) };

            Assert.AreEqual(1, new PrepareWrites().Agreed(targets).Count);
            Assert.IsFalse(asked);
        }

        [Test]
        public void AnApply_GoesOnWithTheModelsWhoseFbxWasAgreedTo_AndWithNoneOnCancel()
        {
            string folder = "Assets/__MeshLabAgreed_" + System.Guid.NewGuid().ToString("N");
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
                PrepareTarget Model(string name)
                {
                    string path = $"{folder}/{name}.obj";
                    File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 0 1\nf 1//1 2//1 3//1\n");
                    AssetDatabase.ImportAsset(path);
                    return PrepareTarget.ForAsset(path);
                }
                var chain = new PrepareChain(null, "none", new IPrepareStep[0]);
                var targets = new[] { (Model("A"), chain), (Model("B"), chain), (Model("C"), chain) };
                var writes = new PrepareWrites();
                writes.fbx[$"{folder}/A.obj"] = new List<string> { FixStep.StepName };
                writes.fbx[$"{folder}/B.obj"] = new List<string> { LodStep.StepName };

                List<string> offered = null;
                FbxOverwritePrompt.Answer = choice =>
                {
                    offered = choice.rows.Select(row => row.changes).ToList();
                    return new HashSet<string> { $"{folder}/B.obj" };
                };
                var agreed = writes.Agreed(targets);
                CollectionAssert.AreEqual(new[] { "repaired and cleaned up", "LODs added" }, offered);
                CollectionAssert.AreEqual(new[] { "B", "C" }, agreed.Select(t => t.target.Name), "the one agreed to, and the one whose file is not replaced");

                FbxOverwritePrompt.Answer = _ => null;
                Assert.IsEmpty(writes.Agreed(targets), "cancelled: none, the one whose file is not replaced neither");
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void AStepsWords_FollowWhatIsSelected()
        {
            var prefab = new PrefabStep(true);
            StringAssert.Contains("makes no prefab", PrepareStepWords.Does(prefab, new[] { PrepareTargetKind.SceneObject }));
            StringAssert.Contains("beside the FBX", PrepareStepWords.Does(prefab, new[] { PrepareTargetKind.ModelAsset }));
            // Static is said where the recipe sets it, and only there.
            foreach (var kinds in new[]
                     {
                         new PrepareTargetKind[0], new[] { PrepareTargetKind.ModelAsset }, new[] { PrepareTargetKind.PrefabAsset }, new[] { PrepareTargetKind.SceneObject },
                         new[] { PrepareTargetKind.ModelAsset, PrepareTargetKind.PrefabAsset },
                     })
            {
                StringAssert.Contains("Static", PrepareStepWords.Does(prefab, kinds));
                StringAssert.DoesNotContain("Static", PrepareStepWords.Does(new PrefabStep(), kinds));
            }
            StringAssert.Contains("no preset", PrepareStepWords.Does(new PresetStep(null), new[] { PrepareTargetKind.ModelAsset }));
            StringAssert.DoesNotContain("recipe", PrepareStepWords.Does(new PresetStep(null), new PrepareTargetKind[0]), "nothing selected: no recipe to speak of");
            foreach (var step in new PrepareRecipe { colliderSurfaces = false }.Steps())
                Assert.IsNotEmpty(PrepareStepWords.Does(step, new PrepareTargetKind[0]), step.Name);
        }

        [Test]
        public void ANewProjectsRecipe_HasLodsUv2AndCollisionOff()
        {
            // What the tab shows with nothing selected, and what the guide says of it.
            var off = new PrepareRecipe { colliderSurfaces = false }.Steps().Where(step => step is SkippedStep).Select(step => step.Name);
            CollectionAssert.AreEqual(new[] { LodStep.StepName, Uv2Step.StepName, CollisionStep.StepName }, off);
        }

        [Test]
        public void WhatACheckMeans_IsSaidOnceUnderTheLastOfItsLines()
        {
            PrepareLine Warning(string subject, string check) => new PrepareLine(PrepareLevel.Warning, subject, check, "found");
            var read = PrepareHelp.ByCheck(new[]
            {
                new PrepareLine(PrepareLevel.Changed, "'Seat'", "Colliders", "made"),
                Warning("'Seat_LOD0'", "Missing lightmap UV"), Warning("'Seat_LOD0'", "Tiny faces"),
                Warning("'Seat_LOD1'", "Missing lightmap UV"), Error("Units", "'Seat'"),
                new PrepareLine(PrepareLevel.Changed, "'Leg'", "Colliders", "made"),
            }).Select(row => row.line.subject + " " + row.line.check + (row.last ? ", then its meaning" : "")).ToList();

            CollectionAssert.AreEqual(new[]
            {
                "'Seat' Units, then its meaning",
                "'Seat_LOD0' Missing lightmap UV", "'Seat_LOD1' Missing lightmap UV, then its meaning", "'Seat_LOD0' Tiny faces, then its meaning",
                "'Seat' Colliders, then its meaning", "'Leg' Colliders, then its meaning",
            }, read, "the worst first, the lines of one check together, a step's own lines as it wrote them");
        }

        [Test]
        public void ANewExportWithoutWhatPrepareHadAdded_IsMissingJustThat()
        {
            var both = new PreparedModels.Note { path = "Assets/Bench.fbx", lods = true, collision = true };
            Assert.IsNull(both.Missing(true, true));
            Assert.AreEqual("LODs and collision", both.Missing(false, false));
            Assert.AreEqual("collision", both.Missing(true, false));
            var lods = new PreparedModels.Note { path = "Assets/Bench.fbx", lods = true };
            Assert.IsNull(lods.Missing(true, false), "Prepare made no collision for it");
            Assert.AreEqual("LODs", lods.Missing(false, true));
        }

        [Test]
        public void SeveralNames_AreCountedAfterTheFirst()
        {
            Assert.AreEqual("A", PrepareRunStamp.Named(new[] { "A" }));
            Assert.AreEqual("A and B", PrepareRunStamp.Named(new[] { "A", "B" }));
            Assert.AreEqual("A and 3 more", PrepareRunStamp.Named(new[] { "A", "B", "C", "D" }));
        }

        [Test]
        public void ARunsStamp_StandsUntilTheObjectOrTheRecipeChanges()
        {
            var root = new GameObject("Bench");
            owned.Add(root);
            var recipe = new PrepareRecipe();
            var target = PrepareTarget.ForSceneObject(root);
            var stamp = new PrepareRunStamp(new[] { (target, new PrepareChain(recipe, "given", new IPrepareStep[0])) });
            Assert.IsNull(stamp.Changed());

            recipe.lods = true;
            Assert.AreEqual("the recipe 'Static meshes' changed", stamp.Changed());
            recipe.lods = false;
            Assert.IsNull(stamp.Changed(), "as it was again");

            root.AddComponent<BoxCollider>();
            Assert.AreEqual("Bench changed", stamp.Changed());
        }

        PrepareRunStamp StampOf(PrepareRecipe recipe)
        {
            var root = new GameObject("SM_Bench");
            owned.Add(root);
            return new PrepareRunStamp(new[] { (PrepareTarget.ForSceneObject(root), new PrepareChain(recipe, "given", new IPrepareStep[0])) });
        }

        [Test]
        public void ARecipeInThePlaceOfTheOneThatWasUsed_IsAChange()
        {
            var settings = MeshLabProjectSettings.Instance;
            var kept = settings.recipes;
            try
            {
                var used = new PrepareRecipe { lods = true };
                settings.recipes = new List<PrepareRecipe> { used };
                var stamp = StampOf(used);
                Assert.IsNull(stamp.Changed());

                settings.recipes = new List<PrepareRecipe> { new PrepareRecipe() };
                Assert.AreEqual("the recipe 'Static meshes' changed", stamp.Changed(), "by the same name and folder, as after Reset to Defaults");
                settings.recipes = new List<PrepareRecipe> { used, new PrepareRecipe { name = "Other", namePattern = "Tree_*" } };
                stamp = StampOf(used);
                settings.recipes[1].lods = true;
                Assert.IsNull(stamp.Changed(), "another recipe's step is nothing to this run");
            }
            finally { settings.recipes = kept; }
        }

        [Test]
        public void ThePresetOfTheRecipeEdited_IsAChange()
        {
            var holder = new GameObject("Preset source");
            owned.Add(holder);
            var source = holder.AddComponent<BoxCollider>();
            var preset = new UnityEditor.Presets.Preset(source);
            try
            {
                var recipe = new PrepareRecipe { importerPreset = preset };
                var stamp = StampOf(recipe);
                Assert.IsNull(stamp.Changed());

                source.isTrigger = true;
                Assert.IsTrue(preset.UpdateProperties(source));
                Assert.AreEqual("the recipe 'Static meshes' changed", stamp.Changed());

                recipe.preset = false;
                stamp = StampOf(recipe);
                source.isTrigger = false;
                Assert.IsTrue(preset.UpdateProperties(source));
                Assert.IsNull(stamp.Changed(), "a step that is off sets nothing");
            }
            finally { Object.DestroyImmediate(preset); }
        }

        [Test]
        public void ARunThatChangedTheObjectItself_StillTellsOfARecipeEditedMeanwhile()
        {
            var root = new GameObject("SM_Bench");
            owned.Add(root);
            var recipe = new PrepareRecipe();
            var target = PrepareTarget.ForSceneObject(root);
            var stamp = new PrepareRunStamp(new[] { (target, new PrepareChain(recipe, "given", new IPrepareStep[0])) });

            root.name = "Bench";
            root.AddComponent<BoxCollider>();
            stamp.TakeFiles();
            Assert.IsNull(stamp.Changed(), "the run's own changes");

            recipe.lods = true;
            stamp.TakeFiles();
            Assert.AreEqual("the recipe 'Static meshes' changed", stamp.Changed(), "the run went by the recipe as it was");
            recipe.lods = false;

            root.AddComponent<BoxCollider>();
            Assert.AreEqual("Bench changed", stamp.Changed(), "by the name it has now");
        }
    }
}
