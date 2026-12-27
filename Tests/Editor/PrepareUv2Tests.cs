// PrepareUv2Tests.cs — the UV2 prepare step: a model whose sidecar holds UV2 is left as it is, one with none gets the
// Full Pipeline's UV2; what the step reports of a making that applied, refused or stopped, and with sidecars off; in the
// steps of a job it gives the editor its frames; one call in the editor itself makes nothing; and, on an exported FBX
// with two levels, the making itself: the UV2 applied and kept in the sidecar.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareUv2Tests
    {
        [Test]
        public void TheStep_IsOffUntilARecipeTurnsItOn()
        {
            Assert.IsFalse(new PrepareRecipe().uv2);
        }

        [Test]
        public void Uv2_IsSkippedOnWhatIsNotMadeFromAModel()
        {
            var root = new GameObject("Bench");
            try
            {
                var result = PrepareRunner.Preview(PrepareTarget.ForSceneObject(root), new IPrepareStep[] { new Uv2Step() });
                StringAssert.Contains("not made from a model", result.Steps.Single().Skipped);
            }
            finally { Object.DestroyImmediate(root); }
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        readonly List<Object> owned = new List<Object>();
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MeshLabPrepareUv2_" + Guid.NewGuid().ToString("N");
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

        // A making that applies nothing and answers as told, noting what it was asked.
        sealed class Making
        {
            internal readonly List<(string model, bool sliced)> asked = new List<(string, bool)>();
            internal Func<ModelUv2> answer = () => new ModelUv2 { applied = true, repacked = 1, transferred = 2 };

            internal IEnumerator<float> Make(string model, bool sliced, Action<ModelUv2> over)
            {
                asked.Add((model, sliced));
                yield return .3f;
                yield return .6f;
                over(answer());
            }
        }

        string model;
        string Model => model ??= ExportCrate();

        PrepareContext Context() => new PrepareContext(PrepareTarget.ForAsset(Model), null, false, "closed");

        PrepareReport Applied(Uv2Step step)
        {
            var report = new PrepareReport(Model);
            step.Apply(Context(), report);
            return report;
        }

        [Test]
        public void AModelThatHasUv2FromTheTab_IsLeftAsItIs()
        {
            var making = new Making();
            var step = new Uv2Step(making.Make, _ => true, () => true);
            var plan = new PrepareReport(Model);
            step.Plan(Context(), plan);
            Assert.AreEqual(PrepareLevel.Unchanged, plan.Level, plan.ToString());
            StringAssert.Contains("made by UV2 Transfer (its sidecar)", plan.Lines.Single().message);
            Assert.AreEqual(PrepareLevel.Unchanged, Applied(step).Level);
            CollectionAssert.IsEmpty(making.asked);
        }

        [Test]
        public void AModelWithNone_IsMade_AndTheReportSaysWhatWasRepackedAndTransferred()
        {
            var making = new Making();
            var step = new Uv2Step(making.Make, _ => false, () => true);
            var plan = new PrepareReport(Model);
            step.Plan(Context(), plan);
            Assert.AreEqual(PrepareLevel.Changed, plan.Level, plan.ToString());
            CollectionAssert.IsEmpty(making.asked, "a plan makes nothing");

            var applied = Applied(step);
            Assert.IsFalse(making.asked.Single().sliced, "one call");
            var line = applied.Lines.Single();
            Assert.AreEqual(PrepareLevel.Changed, line.level, applied.ToString());
            StringAssert.Contains("made as UV2 Transfer makes it, and applied", line.message);
            StringAssert.Contains("1 mesh of the source LOD repacked", line.details[0]);
            StringAssert.Contains("2 meshes of the other levels transferred", line.details[1]);
        }

        [Test]
        public void ARefusal_RejectedShells_AndSidecarsOff_AreWarnings()
        {
            var making = new Making { answer = () => new ModelUv2 { refusal = "the pipeline was cancelled" } };
            var refused = Applied(new Uv2Step(making.Make, _ => false, () => true));
            Assert.AreEqual(PrepareLevel.Warning, refused.Level, refused.ToString());
            StringAssert.Contains("no lightmap UV was applied: the pipeline was cancelled", refused.Lines.Single().message);

            making.answer = () => new ModelUv2 { applied = true, repacked = 1, shellsRejected = 3 };
            var rejected = Applied(new Uv2Step(making.Make, _ => false, () => false));
            var warnings = rejected.Lines.Where(l => l.level == PrepareLevel.Warning).Select(l => l.message).ToList();
            Assert.AreEqual(2, warnings.Count, rejected.ToString());
            StringAssert.Contains("3 UV islands the transfer could not place", warnings[0]);
            StringAssert.Contains("sidecars are off", warnings[1]);
        }

        [Test]
        public void SidecarsOff_AndAnImportAfter_MakeNothing_ButEitherAloneMakes()
        {
            var making = new Making { answer = () => new ModelUv2 { applied = true, repacked = 1 } };
            var undone = new Uv2Step(making.Make, _ => false, () => false, _ => true);
            var plan = new PrepareReport(Model);
            undone.Plan(Context(), plan);
            Assert.AreEqual(PrepareLevel.Warning, plan.Level, plan.ToString());
            StringAssert.Contains("the Collision step after this one imports the model again", plan.Lines.Single().message);
            Assert.AreEqual(PrepareLevel.Warning, Applied(undone).Level);
            CollectionAssert.IsEmpty(making.asked, "a UV2 the next import would undo is not made");

            Assert.AreEqual(PrepareLevel.Changed, Applied(new Uv2Step(making.Make, _ => false, () => true, _ => true)).Lines.First().level,
                "kept by the sidecar: the import after keeps it");
            Assert.AreEqual(PrepareLevel.Changed, Applied(new Uv2Step(making.Make, _ => false, () => false, _ => false)).Lines.First().level,
                "no import after: made, with the one-import warning");
        }

        [Test]
        public void ARecipe_WithCollision_TellsTheUv2StepOfItsImport()
        {
            var recipe = new PrepareRecipe { uv2 = true, collision = true };
            Assert.IsTrue(recipe.Steps().OfType<Uv2Step>().Single().ImportedAfterSet);
            recipe.collision = false;
            Assert.IsFalse(recipe.Steps().OfType<Uv2Step>().Single().ImportedAfterSet);
        }

        [Test]
        public void InTheStepsOfAJob_TheMakingGivesTheEditorItsFrames_AndStoppedItSaysSo()
        {
            var making = new Making();
            var step = new Uv2Step(making.Make, _ => false, () => true);
            var report = new PrepareReport(Model);
            int frames = 0;
            using (var run = step.ApplySteps(Context(), report))
                while (run.MoveNext()) frames++;
            Assert.AreEqual(2, frames);
            Assert.IsTrue(making.asked.Single().sliced);
            Assert.AreEqual(PrepareLevel.Changed, report.Level, report.ToString());

            var stopped = new PrepareReport(Model);
            using (var run = step.ApplySteps(Context(), stopped))
                Assert.IsTrue(run.MoveNext());
            StringAssert.Contains("stopped before its end", stopped.Lines.Single().message);
        }

        [Test]
        public void OneCallInTheEditorItself_MakesNothingAndSaysWhereTo()
        {
            Assume.That(Application.isBatchMode, Is.False, "in batch mode one call makes the UV2: nothing draws there");
            var report = Applied(new Uv2Step(has: _ => false));
            StringAssert.Contains("Apply from the Prepare tab", report.Lines.Single().message);
        }

        // SM_Crate.fbx: a box and its two levels as nodes named _LOD0, _LOD1 under a root, so the import groups them.
        string ExportCrate()
        {
            var root = new GameObject("SM_Crate"); owned.Add(root);
            var material = new Material(Shader.Find("Standard")) { name = "M_Crate" }; owned.Add(material);
            for (int level = 0; level < 2; level++)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var mesh = Object.Instantiate(cube.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(cube);
                mesh.name = "Crate_LOD" + level; owned.Add(mesh);
                var node = new GameObject("Crate_LOD" + level); node.transform.SetParent(root.transform, false);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                node.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
            string fbxPath = $"{folder}/SM_Crate.fbx";
            FbxExport.Write(fbxPath, root);
            AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceSynchronousImport);
            return fbxPath;
        }

        [Test]
        public void TheMaking_AppliesTheFullPipelinesUv2_AndASecondRunLeavesIt()
        {
            bool mode = ModelUv2.Kept;
            try
            {
                if (!mode) PostprocessorDefineManager.SetEnabled(true);
                CheckSavedUv2();
            }
            finally { if (!mode) PostprocessorDefineManager.SetEnabled(false); }
        }

        void CheckSavedUv2()
        {
            int scenes = UnityEngine.SceneManagement.SceneManager.sceneCount;
            Assert.IsFalse(ModelUv2.Has(Model));
            int meshes = WorkingMeshes();

            ModelUv2 made = null;
            using (var steps = UvTransferWorkflow.MakeForModel(Model, false, result => made = result))
                while (steps.MoveNext()) { }

            Assert.IsNotNull(made);
            Assert.IsNull(made.refusal, made.refusal);
            Assert.IsTrue(made.applied);
            Assert.AreEqual(1, made.repacked, "LOD0 repacked");
            Assert.AreEqual(1, made.transferred, "LOD1 transferred");
            Assert.IsTrue(ModelUv2.Has(Model), "the sidecar holds the UV2");
            Assert.AreEqual(scenes, UnityEngine.SceneManagement.SceneManager.sceneCount, "the preview scene is closed");
            Assert.LessOrEqual(WorkingMeshes(), meshes,
                "the pipeline's meshes go with the instance, also those of the entries Apply's refresh replaced");
            Assert.IsFalse(PrepareRunner.Preview(PrepareTarget.ForAsset(Model), new IPrepareStep[] { new Uv2Step(UvTransferWorkflow.MakeForModel) }).Changes,
                "a second run changes nothing");
        }

        [Test]
        public void PrepareWithoutSidecarsShowsBothLevelsUntilTheNextImport()
        {
            bool mode = ModelUv2.Kept;
            string path = Model;
            try
            {
                if (mode) PostprocessorDefineManager.SetEnabled(false);
                ModelUv2 made = null;
                using (var steps = UvTransferWorkflow.MakeForModel(path, false, result => made = result))
                    while (steps.MoveNext()) { }
                Assert.IsNotNull(made);
                Assert.IsTrue(made.applied, made.refusal);
                Assert.IsFalse(SidecarStore.Exists(path));
                var entries = UvTransferTriedImports.Entries(path);
                Assert.AreEqual(2, entries.Count);
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
                Assert.AreEqual(2, meshes.Length);
                foreach (var mesh in meshes)
                {
                    var entry = entries.Single(saved => saved.meshName == mesh.name);
                    var read = MeshAccess.Readable(mesh, out bool copy);
                    try
                    {
                        // The importer can reorder vertices. Compare in the order of the mesh in the scene.
                        var expected = Uv2AssetPostprocessor.RemapByPosition(entry, entry.uv2, read.vertices,
                            read.uv.ToList(), mesh.name, "UV2").uv;
                        var actual = read.uv2;
                        Assert.IsNotNull(expected);
                        Assert.AreEqual(read.vertexCount, actual.Length);
                        Assert.AreEqual(expected.Length, actual.Length);
                        for (int i = 0; i < actual.Length; i++)
                            Assert.Less(Vector2.Distance(expected[i], actual[i]), 1e-4f, mesh.name + " vertex " + i);
                    }
                    finally { if (copy) Object.DestroyImmediate(read); }
                }
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                Assert.IsFalse(UvTransferTriedImports.Holds(path));
            }
            finally
            {
                UvTransferTriedImports.Forget(new[] { path });
                UvTransferInputPreparation.PutBack(path);
                if (mode) PostprocessorDefineManager.SetEnabled(true);
            }
        }

        [UnityTest]
        public IEnumerator ACancelOfTheJob_StopsThePipelineBeforeTheJobIsOver()
        {
            string fbx = Model;
            int meshes = WorkingMeshes();
            ModelUv2 made = null;
            bool began = false, pipelineOver = false;
            UiJobOutcome? outcome = null;
            // Begun with the first step: a job cancelled before it has no pipeline to wait for.
            IEnumerator<float> Making()
            {
                using var steps = UvTransferWorkflow.MakeForModel(fbx, true, result => made = result);
                while (steps.MoveNext())
                {
                    began = true;
                    yield return steps.Current;
                }
            }
            var job = new UiJob("Prepare").InSlices("UV2", Making).Then((ended, _) => { outcome = ended; pipelineOver = made != null; });
            Assert.IsTrue(job.Start());
            while (!began && outcome == null) yield return null;
            Assert.IsNull(made, "The pipeline is still running.");

            UvProgress.RequestCancel(); // the strip's Cancel, the pipeline still at its first meshes
            while (outcome == null) yield return null;

            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.IsTrue(pipelineOver, "The job ended while the pipeline went on behind it.");
            Assert.AreEqual("the pipeline was cancelled", made.refusal);
            Assert.IsFalse(made.applied || ModelUv2.Has(fbx));
            Assert.IsNull(UiJob.BusyReason, "Nothing of the run is left open.");
            Assert.LessOrEqual(WorkingMeshes(), meshes, "What the pipeline worked on goes with it.");
        }

        // Meshes in memory that are no asset's: the working meshes a run leaves behind.
        static int WorkingMeshes() => Resources.FindObjectsOfTypeAll<Mesh>().Count(mesh => !EditorUtility.IsPersistent(mesh));
#endif
    }
}
