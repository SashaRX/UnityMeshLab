// PrepareLodTests.cs — the LOD prepare step: a model that has levels is left as it is, one with none gets them made
// by LOD Gen; what the step reports of a making that wrote, refused or stopped; in the steps of a job it gives the
// editor its frames; one call in the editor itself makes nothing; and, on an exported FBX, the making itself: the
// levels written into the file and found again. Also the LOD group a model's levels are made in, and a scene target
// found again after the renames reopened its scene.
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PrepareLodTests
    {
        [Test]
        public void TheStep_IsOffUntilARecipeTurnsItOn_AndMakesLodGensLevels()
        {
            Assert.IsFalse(new PrepareRecipe().lods, "off until a recipe turns it on");
            Assert.AreEqual(ModelLods.DefaultCount, new PrepareRecipe().lodCount);
            var options = ModelLods.Options(9);
            Assert.AreEqual(4, options.count, "at most four levels");
            Assert.AreEqual(1f / 3, options.ratios[0], 1e-6f);
            Assert.IsTrue(options.core.IsValid);
            Assert.AreEqual(1, ModelLods.Options(0).count, "at least one");
        }

        [Test]
        public void Lod_IsSkippedOnWhatIsNotMadeFromAModel()
        {
            var root = new GameObject("Bench");
            try
            {
                var result = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { new LodStep() });
                StringAssert.Contains("not made from a model", result.Steps.Single().Skipped);
            }
            finally { Object.DestroyImmediate(root); }
        }

        static GameObject Node(string name, Transform parent)
        {
            var node = GameObject.CreatePrimitive(PrimitiveType.Cube);
            node.name = name;
            if (parent != null) node.transform.SetParent(parent, false);
            return node;
        }

        [Test]
        public void AModelWithNoLodGroup_TakesOneOfAllItsMeshes_ButItsCollision_AndAModelWithAGroupThatLeavesAMeshOut_IsRefused()
        {
            var none = new GameObject("SM_Crate");
            var two = new GameObject("SM_Two");
            var apart = new GameObject("SM_Apart");
            try
            {
                Node("Crate", none.transform);
                Node("Lid", none.transform);
                Node("Crate_COL", none.transform);
                var group = ModelLods.Group(none, out string refusal);
                Assert.IsNull(refusal, refusal);
                Assert.AreEqual(1, group.GetLODs().Length);
                CollectionAssert.AreEquivalent(new[] { "Crate", "Lid" }, group.GetLODs()[0].renderers.Select(r => r.name));

                var a = Node("A", two.transform); a.AddComponent<LODGroup>();
                var b = Node("B", two.transform); b.AddComponent<LODGroup>();
                Assert.IsNull(ModelLods.Group(two, out refusal));
                StringAssert.Contains("2 LOD groups", refusal);

                var held = Node("Held", apart.transform);
                Node("Post", apart.transform);
                apart.AddComponent<LODGroup>().SetLODs(new[] { new LOD(.5f, new Renderer[] { held.GetComponent<MeshRenderer>() }) });
                Assert.IsNull(ModelLods.Group(apart, out refusal));
                StringAssert.Contains("does not hold 'Post'", refusal);
            }
            finally
            {
                Object.DestroyImmediate(none);
                Object.DestroyImmediate(two);
                Object.DestroyImmediate(apart);
            }
        }

        // The making of a model whose source node had to be renamed first, and whose levels the file then did not take.
        static IEnumerator<float> OnlyRenamed(string model, LodPipelineOps.Options options, bool sliced, Action<ModelLods> over)
        {
            var made = new ModelLods();
            made.renamed.Add("Crate_LOD0");
            over(made);
            yield return .1f;
            made.refusal = "the FBX was not written (see the Console)";
            over(made);
        }

        [Test]
        public void SourceNodesRenamedInTheFile_AreAChange_AlsoWithNoLevelWritten_AndStoppedAfterThem()
        {
            var root = new GameObject("SM_Crate");
            try
            {
                var target = PrepareTarget.ForSceneObject(root);
                var context = new PrepareContext(target, root, true);
                var step = new LodStep(make: OnlyRenamed, levelsOf: _ => 1);
                var refused = new PrepareReport("SM_Crate");
                step.Apply(context, refused);
                var stopped = new PrepareReport("SM_Crate");
                using (var run = step.ApplySteps(context, stopped)) Assert.IsTrue(run.MoveNext());

                foreach (var (report, why) in new[] { (refused, "the FBX was not written"), (stopped, "stopped before its end") })
                {
                    string warning = report.Lines.Single(line => line.level == PrepareLevel.Warning).message;
                    StringAssert.Contains(why, warning);
                    StringAssert.Contains("only its source nodes were renamed", warning);
                    StringAssert.Contains("Crate_LOD0", report.Lines.Single(line => line.level == PrepareLevel.Changed).message);
                    var result = new PrepareResult(target, new List<PrepareStepResult> { new PrepareStepResult(step, null, report, made: true) }, true);
                    Assert.IsTrue(result.ChangesMade, "the run is not told as having changed nothing");
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        readonly List<Object> owned = new List<Object>();
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MeshLabPrepareLod_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = null;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void ASceneTargetIsFoundAgainAfterItsSceneIsReopened()
        {
            try
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                new GameObject("First");
                var holder = new GameObject("Holder");
                var target = new GameObject("SM_Crate");
                target.transform.SetParent(holder.transform);
                string scenePath = folder + "/Scene.unity";
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
                var prepared = PrepareTarget.ForSceneObject(target);
                var context = new PrepareContext(prepared, prepared.SceneObject, true);
                prepared.Remember();

                EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                Assert.IsTrue(target == null, "the reopen destroyed the old object");

                var found = prepared.SceneObject;
                Assert.IsNotNull(found, "found again in the reopened scene");
                Assert.AreEqual("SM_Crate", found.name);
                Assert.AreEqual("Holder", found.transform.parent.name);
                Assert.AreSame(found, context.Root, "the run's hierarchy is the object found again");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        [Test]
        public void ASceneTargetIsNotTakenForAnotherObjectInItsPlace()
        {
            try
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var target = new GameObject("SM_Crate");
                string scenePath = folder + "/Scene.unity";
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
                var prepared = PrepareTarget.ForSceneObject(target);
                prepared.Remember();
                target.name = "Other";
                Assert.IsTrue(EditorSceneManager.SaveScene(SceneManager.GetActiveScene()));

                EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                Assert.IsNull(prepared.SceneObject, "an object of another name in the place is not the target");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        // A making that writes nothing and answers as told, noting what it was asked.
        sealed class Making
        {
            internal readonly List<(string model, LodPipelineOps.Options options, bool sliced)> asked = new List<(string, LodPipelineOps.Options, bool)>();
            internal Func<ModelLods> answer = () => Written();

            internal IEnumerator<float> Make(string model, LodPipelineOps.Options options, bool sliced, Action<ModelLods> over)
            {
                asked.Add((model, options, sliced));
                yield return .3f;
                yield return .6f;
                over(answer());
            }

            internal static ModelLods Written()
            {
                var made = new ModelLods { written = true };
                made.levels.Add(new LodPipelineOps.LodInfo { meshName = "Crate_LOD1", lodLevel = 1, simplifiedTris = 40, actualRatio = .4f, targetRatio = 1f / 3 });
                made.levels.Add(new LodPipelineOps.LodInfo { meshName = "Crate_LOD2", lodLevel = 2, simplifiedTris = 12, actualRatio = .12f, targetRatio = 1f / 9 });
                return made;
            }
        }

        // A model asset to run the step on, exported once a test; the step reads its levels through levelsOf.
        string model;
        string Model => model ??= ExportBall();

        PrepareContext Context() => new PrepareContext(PrepareTarget.ForAsset(Model), null, false, "closed");

        PrepareReport Applied(LodStep step)
        {
            var report = new PrepareReport(Model);
            step.Apply(Context(), report);
            return report;
        }

        [Test]
        public void AModelThatHasLevels_IsLeftAsItIs()
        {
            var making = new Making();
            var step = new LodStep(make: making.Make, levelsOf: _ => 3);

            var plan = new PrepareReport(Model);
            step.Plan(Context(), plan);
            var applied = Applied(step);

            Assert.AreEqual(PrepareLevel.Unchanged, plan.Level, plan.ToString());
            StringAssert.Contains("has 3 LODs", plan.Lines.Single().message);
            Assert.AreEqual(PrepareLevel.Unchanged, applied.Level, applied.ToString());
            CollectionAssert.IsEmpty(making.asked, "nothing is made of a model that has levels");
        }

        [Test]
        public void AModelWithNone_GetsTheRecipesLevels_AndTheReportListsThem()
        {
            var making = new Making();
            var step = new LodStep(3, making.Make, _ => 1);

            var plan = new PrepareReport(Model);
            step.Plan(Context(), plan);
            Assert.AreEqual(PrepareLevel.Changed, plan.Level, plan.ToString());
            StringAssert.Contains("3 LODs are made as LOD Gen does", plan.Lines.Single().message);
            CollectionAssert.IsEmpty(making.asked, "a plan makes nothing");

            var applied = Applied(step);
            Assert.AreEqual(Model, making.asked.Single().model);
            Assert.AreEqual(3, making.asked[0].options.count);
            Assert.IsFalse(making.asked[0].sliced, "one call");
            var line = applied.Lines.Single();
            Assert.AreEqual(PrepareLevel.Changed, line.level);
            StringAssert.Contains("2 LODs made as LOD Gen does and written into the FBX", line.message);
            StringAssert.Contains("Crate_LOD1: 100 → 40 triangles", line.details[0]);
        }

        [Test]
        public void AMakingThatRefuses_AndALevelOverItsCeiling_AreWarnings()
        {
            var making = new Making { answer = () => new ModelLods { refusal = "Source mesh 'Crate' has no faces" } };
            var refused = Applied(new LodStep(make: making.Make, levelsOf: _ => 1));
            Assert.AreEqual(PrepareLevel.Warning, refused.Level, refused.ToString());
            StringAssert.Contains("no LODs were written: Source mesh 'Crate' has no faces", refused.Lines.Single().message);

            making.answer = () =>
            {
                var made = Making.Written();
                made.levels.Add(new LodPipelineOps.LodInfo { meshName = "Crate_LOD3", lodLevel = 3, simplifiedTris = 30, actualRatio = .3f, targetNotReached = true, reductionNote = "held by UV0 seams" });
                return made;
            };
            var held = Applied(new LodStep(make: making.Make, levelsOf: _ => 1));
            var warning = held.Lines.Single(l => l.level == PrepareLevel.Warning);
            Assert.AreEqual("'Crate_LOD3'", warning.subject);
            StringAssert.Contains("held by UV0 seams", warning.message);
        }

        [Test]
        public void AModelWhoseSourceNodesWereOnlyRenamed_IsNotNotedAsHavingLods()
        {
            var report = Applied(new LodStep(make: OnlyRenamed, levelsOf: _ => 1));
            try
            {
                PreparedModels.Applied(new PrepareResult(PrepareTarget.ForAsset(Model),
                    new List<PrepareStepResult> { new PrepareStepResult(new LodStep(), null, report, made: true) }, true));
                CollectionAssert.DoesNotContain(PreparedModels.Lost, Model, "it never had LODs to lose");
            }
            finally { PreparedModels.Forget(Model); }
        }

        [Test]
        public void SourceNodesRenamedBeforeTheMakingFailedOrStopped_AreAChangeOfTheModel()
        {
            ModelLods Renamed()
            {
                var made = new ModelLods { refusal = "the FBX was not written" };
                made.renamed.Add("Ball_LOD0");
                return made;
            }
            var making = new Making { answer = Renamed };
            var refused = Applied(new LodStep(make: making.Make, levelsOf: _ => 1));
            StringAssert.Contains("Ball_LOD0", refused.Lines.Single(l => l.level == PrepareLevel.Changed).message);
            Assert.AreNotEqual("LOD", refused.Lines.Single(l => l.level == PrepareLevel.Changed).check, "the names are changed, no LOD was made");
            StringAssert.Contains("only its source nodes were renamed", refused.Lines.Single(l => l.level == PrepareLevel.Warning).message);

            // Told as soon as the file holds the names, then stopped.
            IEnumerator<float> Stopped(string path, LodPipelineOps.Options options, bool sliced, Action<ModelLods> over)
            {
                over(Renamed());
                yield return .3f;
                yield return .6f;
            }
            var report = new PrepareReport(Model);
            using (var run = new LodStep(make: Stopped, levelsOf: _ => 1).ApplySteps(Context(), report))
                Assert.IsTrue(run.MoveNext());
            Assert.AreEqual(1, report.Count(PrepareLevel.Changed), report.ToString());
            StringAssert.Contains("stopped before its end", report.Lines.Single(l => l.level == PrepareLevel.Warning).message);
        }

        [Test]
        public void InTheStepsOfAJob_TheMakingGivesTheEditorItsFrames_AndStoppedItSaysSo()
        {
            var making = new Making();
            var step = new LodStep(make: making.Make, levelsOf: _ => 1);

            var report = new PrepareReport(Model);
            int frames = 0;
            using (var run = step.ApplySteps(Context(), report))
                while (run.MoveNext()) frames++;
            Assert.AreEqual(2, frames, "each step of the making is a frame of the editor's");
            Assert.IsTrue(making.asked.Single().sliced);
            Assert.AreEqual(PrepareLevel.Changed, report.Level, report.ToString());

            var stopped = new PrepareReport(Model);
            using (var run = step.ApplySteps(Context(), stopped))
                Assert.IsTrue(run.MoveNext());
            Assert.AreEqual(PrepareLevel.Warning, stopped.Level, stopped.ToString());
            StringAssert.Contains("stopped before its end", stopped.Lines.Single().message);
        }

        [Test]
        public void OneCallInTheEditorItself_MakesNothingAndSaysWhereTo()
        {
            Assume.That(Application.isBatchMode, Is.False, "in batch mode one call makes the levels: nothing draws there");
            var report = Applied(new LodStep(levelsOf: _ => 1));
            var line = report.Lines.Single();
            Assert.AreEqual(PrepareLevel.Warning, line.level, report.ToString());
            StringAssert.Contains("Apply from the Prepare tab", line.message);
        }

        [Test]
        public void ASourceNodeWithNoLodSuffix_TakesLod0_AMeshOnTheRoot_IsRefused()
        {
            var model = new GameObject("SM_Crate"); owned.Add(model);
            Node("Crate", model.transform);
            Node("Lid_LOD0", model.transform);
            Node("Crate_COL", model.transform);
            var renames = ModelLods.SourceRenames(model, out string refusal);
            Assert.IsNull(refusal, refusal);
            Assert.AreEqual("Crate_LOD0", renames.Single().name, "Lid_LOD0 is named already, the collision mesh is no source");

            var flat = GameObject.CreatePrimitive(PrimitiveType.Cube); owned.Add(flat);
            Assert.IsNull(ModelLods.SourceRenames(flat, out refusal));
            StringAssert.Contains("on the model's root", refusal);
            Assert.IsNotNull(ModelLods.SourceRenames(flat, out refusal, rootMeshGetsNode: true), "Preserve Hierarchy is turned on before: it has a node then");
        }

        [Test]
        public void AMeshOnTheModelsRoot_IsRefusedInThePlan_AndTheRunKeepsToIt_UnlessThePresetGivesItANode()
        {
            var root = new GameObject("SM_Flat"); owned.Add(root);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube); owned.Add(cube);
            root.AddComponent<MeshFilter>().sharedMesh = cube.GetComponent<MeshFilter>().sharedMesh;
            root.AddComponent<MeshRenderer>().sharedMaterial = cube.GetComponent<MeshRenderer>().sharedMaterial;
            model = $"{folder}/SM_Flat.fbx";
            FbxExport.Write(model, root);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            Assume.That(AssetDatabase.LoadAssetAtPath<GameObject>(model).GetComponent<MeshFilter>(), Is.Not.Null, "one mesh and no Preserve Hierarchy: it is on the root");

            var making = new Making();
            var step = new LodStep(make: making.Make, levelsOf: _ => 1);
            var plan = new PrepareReport(model);
            step.Plan(Context(), plan);
            StringAssert.Contains("none can be made: its mesh is on the model's root", plan.Lines.Single().message);
            Assert.AreEqual(PrepareLevel.Warning, Applied(step).Level);
            CollectionAssert.IsEmpty(making.asked, "nobody was told that the file is written");

            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.preserveHierarchy = true;
            var preset = new UnityEditor.Presets.Preset(importer); owned.Add(preset);
            importer.preserveHierarchy = false;
            var context = Context();
            new PresetStep(preset).Plan(context, new PrepareReport(model));
            Assert.IsTrue(context.RootMeshGetsNode);
            plan = new PrepareReport(model);
            step.Plan(context, plan);
            Assert.AreEqual(PrepareLevel.Changed, plan.Level, plan.ToString());
            Applied(step);
            Assert.AreEqual(1, making.asked.Count);
        }

        // SM_Ball.fbx: one sphere under a root, no levels.
        string ExportBall()
        {
            var root = new GameObject("SM_Ball"); owned.Add(root);
            var material = new Material(Shader.Find("Standard")) { name = "M_Ball" }; owned.Add(material);
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var mesh = Object.Instantiate(sphere.GetComponent<MeshFilter>().sharedMesh);
            mesh.name = "Ball"; owned.Add(mesh);
            Object.DestroyImmediate(sphere);
            var ball = new GameObject("Ball"); ball.transform.SetParent(root.transform, false);
            ball.AddComponent<MeshFilter>().sharedMesh = mesh;
            ball.AddComponent<MeshRenderer>().sharedMaterial = material;
            string fbxPath = $"{folder}/SM_Ball.fbx";
            FbxExport.Write(fbxPath, root);
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceSynchronousImport);
            return fbxPath;
        }

        [Test]
        public void TheMaking_WritesTheLevelsIntoTheFbx_AndASecondRunLeavesThem()
        {
            Assume.That(LodReducer.NativeReady(out _), Is.True, "the LOD core needs the native plugin");
            string fbxPath = ExportBall();
            Assert.IsFalse(ModelLods.Has(fbxPath, out _));
            int scenes = UnityEngine.SceneManagement.SceneManager.sceneCount;

            ModelLods made = null;
            using (var steps = ModelLods.Make(fbxPath, ModelLods.Options(2), false, result => made = result))
                while (steps.MoveNext()) { }

            Assert.IsNotNull(made);
            Assert.IsNull(made.refusal, made.refusal);
            Assert.IsTrue(made.written);
            Assert.AreEqual(2, made.levels.Count, "two levels of the one mesh");
            Assert.IsTrue(ModelLods.Has(fbxPath, out int levels), "the reimported model holds the levels");
            Assert.AreEqual(3, levels);
            CollectionAssert.AreEqual(new[] { "Ball_LOD0" }, made.renamed, "the source node took the LOD0 name before the levels were written beside it");
            Assert.IsFalse(made.ungrouped, "LOD0's node took its _LOD0 name: the import groups the levels");
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath).GetComponentInChildren<LODGroup>(true));
            Assert.AreEqual(scenes, UnityEngine.SceneManagement.SceneManager.sceneCount, "the preview scene the levels were made in is closed");

            var again = PrepareRunner.Preview(PrepareTarget.ForAsset(fbxPath), new IPrepareStep[] { new LodStep(2, ModelLods.Make) });
            Assert.IsFalse(again.Changes, "a second run changes nothing: " + again);
        }
#endif
    }
}
