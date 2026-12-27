// PrepareBatchTests.cs — a prepare run over a project's models from the command line: a model whose run ends in an
// error is reported as far as it came, the models after it go on, and the run says that it failed.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareBatchTests
    {
        readonly List<Object> owned = new List<Object>();
        string folder;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MeshLabPrepareBatch_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        string Asset(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            string path = $"{folder}/{name}.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            return path;
        }

        static readonly PrepareRecipe[] Recipes = { new PrepareRecipe { namePattern = "SM_*", colliderSurfaces = false } };

        // Changes the model's file, as Fix does.
        sealed class File : IImporterStep
        {
            public string Name => FixStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", "Fix", "clamped");
            public void Apply(PrepareContext context, PrepareReport report) => Plan(context, report);
        }

        // Puts a collider on the root; on the target named it throws, in its plan or in its change.
        sealed class Collides : IPrepareStep
        {
            readonly string failsOn;
            readonly bool inThePlan;
            internal Collides(string failsOn, bool inThePlan) { this.failsOn = failsOn; this.inThePlan = inThePlan; }
            public string Name => ColliderStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report)
            {
                if (inThePlan) Fail(context);
                report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            }
            public void Apply(PrepareContext context, PrepareReport report)
            {
                Fail(context);
                context.AddComponent<BoxCollider>(context.Root);
                report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            }
            void Fail(PrepareContext context)
            {
                if (context.Target.Name == failsOn) throw new InvalidOperationException("the mesh is broken");
            }
        }

        // The batch over three assets, the middle one failing, through the given steps in place of the recipe's.
        PrepareBatch.Outcome Run(bool inThePlan, bool apply)
        {
            var paths = new[] { Asset("SM_Bench"), Asset("SM_Broken"), Asset("SM_Crate"), Asset("Rock") };
            var steps = new IPrepareStep[] { new File(), new Collides("SM_Broken", inThePlan) };
            LogAssert.Expect(LogType.Error, new Regex("SM_Broken.prefab: preparing it failed; the models after it go on"));
            return PrepareBatch.Prepare(paths, Recipes, apply,
                (target, chain, applied, over) => PrepareRunner.Run(target, new PrepareChain(chain.Recipe, chain.Match, steps), applied, over));
        }

        static bool HasCollider(PrepareResult result)
            => AssetDatabase.LoadAssetAtPath<GameObject>(result.Target.AssetPath).GetComponent<BoxCollider>() != null;

        [Test]
        public void AModelWhoseRunThrows_IsReportedAsFarAsItCame_AndTheOnesAfterItGoOn()
        {
            var outcome = Run(inThePlan: false, apply: true);

            Assert.IsTrue(outcome.Failed);
            CollectionAssert.AreEqual(new[] { "SM_Bench", "SM_Broken", "SM_Crate" }, outcome.results.Select(r => r.Target.Name));
            CollectionAssert.AreEqual(new[] { true, false, true }, outcome.results.Select(HasCollider), "the ones around it are prepared");
            Assert.IsTrue(outcome.results[1].PartlyApplied, "its file was changed before the error: " + outcome.results[1]);
            string report = PrepareBatch.Report(outcome);
            StringAssert.Contains("3 models prepared, 3 changed, 1 not applied, 1 matched no recipe, 1 ended by an error", report);
            StringAssert.Contains("SM_Broken.prefab: preparing it failed: the mesh is broken", report);
        }

        [Test]
        public void AModelWhosePlanThrows_ChangedNothing_AndHasItsRowInTheTable()
        {
            var outcome = Run(inThePlan: true, apply: true);

            Assert.IsTrue(outcome.Failed);
            var broken = outcome.results[1];
            Assert.IsFalse(broken.ChangesMade);
            StringAssert.StartsWith("not applied, nothing was changed", broken.State());
            Assert.IsNotNull(broken.Recipe, "which recipe it took is known");
            var rows = PrepareSummary.Of(outcome.results).Csv().TrimEnd('\n').Split('\n');
            Assert.AreEqual(4, rows.Length, "the header and the three models a recipe takes");
            StringAssert.StartsWith("SM_Broken,", rows[2]);
        }

        [Test]
        public void APreviewThatThrows_FailsTheBatch()
        {
            var outcome = Run(inThePlan: true, apply: false);

            Assert.IsTrue(outcome.Failed);
            StringAssert.Contains("3 models checked, 2 would change, 1 would be stopped by errors, 1 matched no recipe, 1 ended by an error", PrepareBatch.Report(outcome));
            Assert.IsFalse(outcome.results.Any(HasCollider));
        }
    }
}
