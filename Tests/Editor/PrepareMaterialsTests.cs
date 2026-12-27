// PrepareMaterialsTests.cs — the importer prepare steps. Materials: the project's material of a
// slot's name, the nearest of several; on an exported FBX, a slot remapped on the importer
// before the variant is made, the whole chain (Materials, Colliders, Prefab) applied once and
// changing nothing the second time, and the variant matching its model's recipe. Preset: the
// settings that differ applied, the model's remaps never, the reason a model is skipped.
// Validate: an error the preset fixes waits for the reimport; one it leaves stops the rest.
// Both importer steps on a scene object made from a model: applied to that model.
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareMaterialsTests
    {
        [Test]
        public void Nearest_OrdersByTheFoldersSharedWithTheModel()
        {
            var paths = new[] { "Assets/Common/M_Wood.mat", "Assets/Props/Benches/M_Wood.mat", "Assets/Props/M_Wood.mat" };
            CollectionAssert.AreEqual(new[] { "Assets/Props/Benches/M_Wood.mat", "Assets/Props/M_Wood.mat", "Assets/Common/M_Wood.mat" },
                MaterialStep.Nearest(paths, "Assets/Props/Benches/Bench.fbx"));
            CollectionAssert.AreEqual(new[] { "Assets/Common/M_Wood.mat", "Assets/Props/Benches/M_Wood.mat", "Assets/Props/M_Wood.mat" },
                MaterialStep.Nearest(paths, null), "no model path: by path");
        }

        [Test]
        public void ManyNamesLookedUpInOneListing_GiveWhatASearchForEachGives()
        {
            string names = "Assets/__MeshLabPrepareNames_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", names.Substring("Assets/".Length));
            AssetDatabase.CreateFolder(names, "Oak");
            try
            {
                foreach (string path in new[] { "M_Oak.mat", "Oak/M_Oak.mat", "M_Oak_Dark.mat", "m_oak_low.mat" })
                    AssetDatabase.CreateAsset(new Material(Shader.Find("Standard")), $"{names}/{path}");
                AssetDatabase.CreateAsset(new Mesh(), names + "/M_Steel.asset");

                var one = MaterialStep.ProjectMaterials(1);
                var many = MaterialStep.ProjectMaterials(40);

                // Only this test's folder: the project may hold materials of these names.
                List<string> Under(IEnumerable<string> paths) => paths.Where(p => p.StartsWith(names + "/", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal).ToList();
                CollectionAssert.AreEqual(new[] { names + "/M_Oak.mat", names + "/Oak/M_Oak.mat" }, Under(many("M_Oak")));
                foreach (string name in new[] { "M_Oak", "M_Oak_Dark", "M_Oak_Low", "m_oak_low", "M_Steel", "Oak", "M_Pine" })
                    CollectionAssert.AreEqual(Under(one(name)), Under(many(name)), name);
            }
            finally { AssetDatabase.DeleteAsset(names); }
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        readonly List<Object> owned = new List<Object>();
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MeshLabPrepareMaterials_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        Mesh Tetra(string name)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward },
                triangles = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 },
            };
            mesh.RecalculateNormals();
            owned.Add(mesh);
            return mesh;
        }

        // SM_Bench.fbx: a seat rendered with 'M_Wood_Oak' and its collision node off the root's placement.
        string ExportBench()
        {
            var root = new GameObject("SM_Bench"); owned.Add(root);
            var oak = new Material(Shader.Find("Standard")) { name = "M_Wood_Oak" }; owned.Add(oak);
            var seat = new GameObject("Seat_LOD0"); seat.transform.SetParent(root.transform, false);
            seat.AddComponent<MeshFilter>().sharedMesh = Tetra("Seat_LOD0");
            seat.AddComponent<MeshRenderer>().sharedMaterial = oak;
            var col = new GameObject("Seat_COL"); col.transform.SetParent(root.transform, false);
            col.transform.localPosition = new Vector3(0, .5f, 0);
            col.AddComponent<MeshFilter>().sharedMesh = Tetra("Seat_COL");
            col.AddComponent<MeshRenderer>().sharedMaterial = oak;
            string fbxPath = $"{folder}/SM_Bench.fbx";
            FbxExport.Write(fbxPath, root);
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceSynchronousImport);
            return fbxPath;
        }

        [Test]
        public void Apply_RemapsTheSlotAndMakesTheVariantOnceThenChangesNothing()
        {
            string fbxPath = ExportBench();
            var project = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(project, $"{folder}/M_Wood_Oak.mat");
            var steps = new IPrepareStep[] { new MaterialStep(), new ColliderStep(), new PrefabStep() };
            var target = PrepareTarget.ForAsset(fbxPath);

            var first = PrepareRunner.Apply(target, steps);

            Assert.IsTrue(first.Applied && first.Changes, first.ToString());
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            // By the asset: the reimport may give the material a new instance.
            string projectPath = $"{folder}/M_Wood_Oak.mat";
            var remap = importer.GetExternalObjectMap().Single(kv => kv.Key.type == typeof(Material) && kv.Key.name == "M_Wood_Oak");
            Assert.AreEqual(projectPath, AssetDatabase.GetAssetPath(remap.Value));
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Bench.prefab");
            Assert.IsNotNull(variant, "the variant next to the model");
            Assert.AreEqual(projectPath, AssetDatabase.GetAssetPath(variant.transform.Find("Seat_LOD0").GetComponent<MeshRenderer>().sharedMaterial),
                "the variant shows the remapped material");
            Assert.IsNotNull(variant.transform.Find("Seat_COL").GetComponent<MeshCollider>());

            var second = PrepareRunner.Apply(target, steps);

            Assert.IsFalse(second.Changes, second.ToString());

            var variantTarget = PrepareTarget.ForAsset($"{folder}/Bench.prefab");
            Assert.AreEqual(fbxPath, variantTarget.ModelPath, "the variant is made from the model");
            var chain = PrepareRecipes.Chain(variantTarget, new[] { new PrepareRecipe { colliderSurfaces = false } });
            Assert.IsNotNull(chain.Recipe, "the variant takes its model's recipe: " + chain.Match);
            StringAssert.Contains("its model 'SM_Bench'", chain.Match);
        }

        // A prefab made by hand around the model: the model under a root of the prefab's own.
        string PrefabAround(string fbxPath, string name)
        {
            var root = new GameObject(name); owned.Add(root);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath));
            instance.transform.SetParent(root.transform, false);
            string path = $"{folder}/{name}.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            return path;
        }

        [Test]
        public void PrefabAsset_AReadyPrefabAroundTheModelIsPreparedThroughItsModel()
        {
            string fbxPath = ExportBench();
            AssetDatabase.CreateAsset(new Material(Shader.Find("Standard")), $"{folder}/M_Wood_Oak.mat");
            string prefab = PrefabAround(fbxPath, "Bench_Park");
            var target = PrepareTarget.ForAsset(prefab);
            Assert.AreEqual(PrepareTargetKind.PrefabAsset, target.Kind);
            Assert.AreEqual(fbxPath, target.ModelPath, "the model under the prefab's own root is the model it is made from");
            var chain = PrepareRecipes.Chain(target, new[] { new PrepareRecipe { colliderSurfaces = false } });
            Assert.IsNotNull(chain.Recipe, "the prefab takes its model's recipe: " + chain.Match);
            var steps = new IPrepareStep[] { new MaterialStep(), new ColliderStep() };
            bool Remapped() => ((ModelImporter)AssetImporter.GetAtPath(fbxPath)).GetExternalObjectMap()
                .Any(kv => kv.Key.type == typeof(Material) && kv.Key.name == "M_Wood_Oak" && kv.Value != null);

            var plan = PrepareRunner.Preview(target, steps);

            Assert.IsNull(plan.Steps[0].Skipped, "Materials runs for a prefab made from a model: " + plan);
            Assert.IsTrue(plan.Changes, plan.ToString());
            Assert.IsFalse(Remapped(), "Preview changes nothing");

            var first = PrepareRunner.Apply(target, steps);

            Assert.IsTrue(first.Applied && first.Changes, first.ToString());
            Assert.IsTrue(Remapped(), "the remap is on the model's importer");
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
            Assert.IsNotNull(saved.GetComponentInChildren<Collider>(true), "the collider is saved in the prefab: " + first);
            Assert.AreEqual($"{folder}/M_Wood_Oak.mat", AssetDatabase.GetAssetPath(saved.GetComponentInChildren<MeshRenderer>(true).sharedMaterial),
                "the prefab shows the remapped material");

            var second = PrepareRunner.Apply(target, steps);

            Assert.IsFalse(second.Changes, second.ToString());
        }

        [Test]
        public void ModelPath_APrefabThatRendersOneModelsMeshesIsMadeFromThatModel()
        {
            string fbxPath = ExportBench();
            var seat = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Mesh>().First(mesh => mesh.name == "Seat_LOD0");
            // The model's mesh on a node of the prefab's own: no instance of the model at all.
            var root = new GameObject("Bench_Loose"); owned.Add(root);
            root.AddComponent<MeshFilter>().sharedMesh = seat;
            root.AddComponent<MeshRenderer>();
            string loose = $"{folder}/Bench_Loose.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, loose);
            Assert.AreEqual(fbxPath, PrepareTarget.ForAsset(loose).ModelPath);

            // A mesh of its own beside the model's: made from no one model.
            var own = Tetra("Own");
            AssetDatabase.CreateAsset(own, $"{folder}/Own.asset");
            owned.Remove(own);
            var part = new GameObject("Part"); part.transform.SetParent(root.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = own;
            string mixed = $"{folder}/Bench_Mixed.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, mixed);
            Assert.IsNull(PrepareTarget.ForAsset(mixed).ModelPath);

            var empty = new GameObject("Empty"); owned.Add(empty);
            Assert.IsNull(PrepareTarget.RenderedModel(empty), "nothing rendered: no model");
        }

        [Test]
        public void SceneObject_PresetAndMaterialsApplyToTheModelItIsMadeFrom()
        {
            string fbxPath = ExportBench();
            string projectPath = $"{folder}/M_Wood_Oak.mat";
            AssetDatabase.CreateAsset(new Material(Shader.Find("Standard")), projectPath);
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            importer.globalScale = 2;
            var preset = new UnityEditor.Presets.Preset(importer);
            AssetDatabase.CreateAsset(preset, $"{folder}/Importer.preset");
            importer.globalScale = 1;
            importer.SaveAndReimport();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath));
            owned.Add(instance);
            var target = PrepareTarget.ForSceneObject(instance);
            Assert.AreEqual(fbxPath, target.ModelPath, "the object is made from the model");
            var steps = new IPrepareStep[] { new PresetStep(preset), new MaterialStep() };
            bool Remapped() => ((ModelImporter)AssetImporter.GetAtPath(fbxPath)).GetExternalObjectMap()
                .Any(kv => kv.Key.type == typeof(Material) && kv.Key.name == "M_Wood_Oak" && AssetDatabase.GetAssetPath(kv.Value) == projectPath);

            var preview = PrepareRunner.Preview(target, steps);

            Assert.IsTrue(preview.Changes, preview.ToString());
            Assert.IsTrue(preview.Steps.All(step => step.Skipped == null), "neither step is skipped on an object made from a model: " + preview);
            Assert.AreEqual(1f, ((ModelImporter)AssetImporter.GetAtPath(fbxPath)).globalScale, "Preview changes nothing");
            Assert.IsFalse(Remapped(), "Preview changes nothing");

            var applied = PrepareRunner.Apply(target, steps);

            Assert.IsTrue(applied.Applied && applied.Changes, applied.ToString());
            Assert.AreEqual(2f, ((ModelImporter)AssetImporter.GetAtPath(fbxPath)).globalScale, "the preset is on the model's importer");
            Assert.IsTrue(Remapped(), "the slot is remapped on the model's importer");
            Assert.IsTrue(instance != null, "the object is still there after its model's reimport");
            Assert.AreEqual(projectPath, AssetDatabase.GetAssetPath(instance.transform.Find("Seat_LOD0").GetComponent<MeshRenderer>().sharedMaterial),
                "the object shows the project's material");

            Assert.IsFalse(PrepareRunner.Apply(target, steps).Changes, "a second run changes nothing");
        }

        [Test]
        public void Preset_AppliesTheDifferingSettingsButNotTheModelsRemaps()
        {
            string fbxPath = ExportBench();
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            var mine = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(mine, $"{folder}/Mine.mat");
            var other = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(other, $"{folder}/Other.mat");
            var slot = new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_Wood_Oak");
            importer.globalScale = 2;
            importer.AddRemap(slot, other);
            var preset = new UnityEditor.Presets.Preset(importer);
            AssetDatabase.CreateAsset(preset, $"{folder}/Importer.preset");
            importer.globalScale = 1;
            importer.AddRemap(slot, mine);
            importer.SaveAndReimport();
            var target = PrepareTarget.ForAsset(fbxPath);
            var step = new PresetStep(preset);

            var plan = PrepareRunner.Preview(target, new IPrepareStep[] { step });
            var line = plan.Steps.Single().Report.Lines.Single();
            Assert.AreEqual(PrepareLevel.Changed, line.level, plan.ToString());
            Assert.IsTrue(line.details.Any(d => d.StartsWith("m_GlobalScale: 1 → 2")), string.Join("\n", line.details));
            Assert.IsFalse(line.details.Any(d => d.StartsWith("m_ExternalObjects")), "the model's remaps are never applied");

            PrepareRunner.Apply(target, new IPrepareStep[] { step });

            importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            Assert.AreEqual(2f, importer.globalScale);
            Assert.AreEqual($"{folder}/Mine.mat", AssetDatabase.GetAssetPath(importer.GetExternalObjectMap()[slot]), "the model keeps its own remap");
            Assert.IsFalse(PrepareRunner.Preview(target, new IPrepareStep[] { step }).Changes, "a second run changes nothing");
        }

        [Test]
        public void Preset_LeavesOutWhatThePresetItselfExcludes()
        {
            string fbxPath = ExportBench();
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            importer.globalScale = 2;
            var preset = new UnityEditor.Presets.Preset(importer) { excludedProperties = new[] { "m_GlobalScale" } };
            owned.Add(preset);
            importer.globalScale = 1;
            importer.SaveAndReimport();

            var plan = PrepareRunner.Preview(PrepareTarget.ForAsset(fbxPath), new IPrepareStep[] { new PresetStep(preset) });

            Assert.IsFalse(plan.Changes, "the preset's own exclusion is not applied, so it is no difference: " + plan);
        }

        [Test]
        public void Preset_SaysWhyItIsSkipped()
        {
            string fbxPath = ExportBench();
            var preset = new UnityEditor.Presets.Preset(AssetImporter.GetAtPath(fbxPath));
            owned.Add(preset);
            var target = PrepareTarget.ForAsset(fbxPath);
            var context = new PrepareContext(target, null, false);
            Assert.IsNull(new PresetStep(preset).SkipReason(context));
            StringAssert.StartsWith(PrepareStepWords.Does(new PresetStep(null), new[] { PrepareTargetKind.ModelAsset }), new PresetStep(null).SkipReason(context), "the step's line and its result say it in the same words");

            var other = PrepareRecipes.Chain(target, new[] { new PrepareRecipe { namePattern = "SK_*", importerPreset = preset } });
            Assert.IsNull(other.Recipe, "a model the recipe's name does not match");
            StringAssert.Contains("no recipe matches 'SM_Bench'", PrepareRunner.Preview(target, other).Steps[0].Skipped);
        }

        static ModelRequirements OnlyImportScale()
        {
            var requirements = new ModelRequirements();
            foreach (var field in typeof(ModelRequirements).GetFields().Where(f => f.FieldType == typeof(RequirementLevel)))
                field.SetValue(requirements, RequirementLevel.Off);
            requirements.importScale = RequirementLevel.Error;
            return requirements;
        }

        [Test]
        public void Validate_ChecksAgainOnceThePresetHasReimportedTheModel()
        {
            string fbxPath = ExportBench();
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            var preset = new UnityEditor.Presets.Preset(importer);   // Scale Factor 1
            owned.Add(preset);
            importer.globalScale = 2;
            importer.SaveAndReimport();
            var target = PrepareTarget.ForAsset(fbxPath);
            var validate = new ValidateStep(OnlyImportScale());

            var alone = PrepareRunner.Apply(target, new IPrepareStep[] { validate });
            Assert.IsFalse(alone.Applied, "Scale Factor 2 is an error: " + alone);

            var steps = new IPrepareStep[] { validate, new PresetStep(preset) };
            var plan = PrepareRunner.Preview(target, steps);
            Assert.AreEqual(PrepareLevel.Error, plan.Steps[0].Report.Level, plan.ToString());
            StringAssert.Contains("checked again once Preset has reimported", plan.Steps[0].Deferred);
            Assert.IsFalse(plan.BlocksApply, "the preset sets Scale Factor 1: " + plan);

            var applied = PrepareRunner.Apply(target, steps);
            Assert.IsTrue(applied.Applied, applied.ToString());
            Assert.AreEqual(1f, ((ModelImporter)AssetImporter.GetAtPath(fbxPath)).globalScale);
            Assert.AreEqual(PrepareLevel.Unchanged, applied.Steps[0].Report.Level, "checked again on the reimported model: " + applied);
        }

        [Test]
        public void Validate_StopsTheStepsAfterWhenTheReimportedModelStillFails()
        {
            string fbxPath = ExportBench();
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            importer.globalScale = 3;
            var preset = new UnityEditor.Presets.Preset(importer);   // Scale Factor 3
            owned.Add(preset);
            importer.globalScale = 2;
            importer.SaveAndReimport();
            var steps = new IPrepareStep[] { new ValidateStep(OnlyImportScale()), new PresetStep(preset), new ColliderStep(), new PrefabStep() };

            var result = PrepareRunner.Apply(PrepareTarget.ForAsset(fbxPath), steps);

            Assert.IsFalse(result.Applied, result.ToString());
            StringAssert.Contains("the model's import settings were changed, the prefab was not made", result.Refused);
            Assert.AreEqual(3f, ((ModelImporter)AssetImporter.GetAtPath(fbxPath)).globalScale, "the preset's change stays");
            StringAssert.StartsWith("not applied", result.Steps[2].Skipped, "the Colliders step was stopped");
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Bench.prefab"), "no variant was saved");
        }

        // A recipe for SM_ models without Validate (the test meshes have no UVs) or surfaces.
        static PrepareRecipe BenchRecipe(bool runOnImport = false)
            => new PrepareRecipe { validate = false, colliderSurfaces = false, runOnImport = runOnImport };

        [Test]
        public void OnImport_ANewModelWaitsAndOnlyARecipeThatRunsOnImportPreparesIt()
        {
            string fbxPath = ExportBench();
            Assert.IsTrue(PrepareOnImport.IsPending(fbxPath), "a model imported for the first time waits for the import to end");

            Assert.IsNull(PrepareOnImport.Chain(fbxPath, new[] { BenchRecipe() }, out _), "its recipe does not run on import");
            Assert.IsNull(PrepareOnImport.JobFor(new[] { fbxPath }, new[] { BenchRecipe() }), "so there is no job to run");
            Assert.IsNull(PrepareOnImport.Chain(fbxPath, new[] { BenchRecipe(), BenchRecipe(runOnImport: true) }, out _), "the first recipe that takes it decides");
            Assert.IsNull(PrepareOnImport.JobFor(new[] { $"{folder}/Gone.fbx" }, new[] { BenchRecipe(runOnImport: true) }), "a model that is no more is none to prepare");
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Bench.prefab"));

            // The models that wait go through their chains as one job, as Prepare ▸ Apply would take them.
            UiJobOutcome? ended = null;
            IReadOnlyList<PrepareResult> results = null;
            var job = PrepareOnImport.JobFor(new[] { fbxPath, fbxPath }, new[] { BenchRecipe(runOnImport: true) },
                (outcome, reached) => { ended = outcome; results = reached; });
            Assert.AreEqual(PrepareOnImport.JobTitle, job.Title);
            CollisionGenerateJobTests.RunToEnd(job);

            Assert.AreEqual(UiJobOutcome.Done, ended);
            Assert.AreEqual(1, results.Count, "a model noted twice is prepared once");
            Assert.IsTrue(results[0].Applied, results[0].ToString());
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Bench.prefab"), "prepared as Apply would");
        }

        [Test]
        public void Batch_PreparesTheModelsARecipeMatchesUnderTheFolders()
        {
            string fbxPath = ExportBench();
            var models = PrepareBatch.Models(new[] { folder });
            CollectionAssert.AreEqual(new[] { fbxPath }, models);

            var preview = PrepareBatch.Prepare(models, new[] { BenchRecipe() }, apply: false);
            Assert.IsTrue(preview.results.Single().Changes, PrepareBatch.Report(preview));
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Bench.prefab"), "a preview changes nothing");

            var other = PrepareBatch.Prepare(models, new[] { new PrepareRecipe { namePattern = "SK_*" } }, apply: true);
            Assert.AreEqual(0, other.results.Count);
            Assert.AreEqual(1, other.unmatched);
            Assert.IsFalse(other.Failed);

            var refused = PrepareBatch.Prepare(models, new[] { new PrepareRecipe { colliderSurfaces = false } }, apply: true);
            Assert.IsTrue(refused.Failed, "Validate's errors (no UVs) refuse it: " + PrepareBatch.Report(refused));

            var applied = PrepareBatch.Prepare(models, new[] { BenchRecipe() }, apply: true);
            Assert.IsFalse(applied.Failed, PrepareBatch.Report(applied));
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Bench.prefab"));
            StringAssert.Contains("1 model prepared, 1 changed, 0 not applied, 0 matched no recipe", PrepareBatch.Report(applied));
        }

        [Test]
        public void Plan_WarnsOfASlotWithNoProjectMaterial()
        {
            string fbxPath = ExportBench();
            var result = PrepareRunner.Preview(PrepareTarget.ForAsset(fbxPath), new IPrepareStep[] { new MaterialStep() });
            var line = result.Steps.Single().Report.Lines.Single();
            Assert.AreEqual(PrepareLevel.Warning, line.level, result.ToString());
            Assert.AreEqual("'M_Wood_Oak'", line.subject);
        }
#endif
    }
}
