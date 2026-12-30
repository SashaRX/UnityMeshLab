// PrepareJobTests.cs — a prepare run over several targets as a job (PrepareJob), as the Prepare tab, the
// Prepare menu items and Run on First Import run it: a target after another, a step with its change in steps
// giving the editor its frames, an error in one target's turn leaving the others to go on, a cancel
// reporting the target in flight as far as it came, and the run in one line for the log.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareJobTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            if (UiJob.Current != null)
            {
                UiJob.Current.Cancel();
                CollisionGenerateJobTests.Pump(UiJob.Current);
            }
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        PrepareTarget Target(string name)
        {
            var root = new GameObject(name);
            owned.Add(root);
            return PrepareTarget.ForSceneObject(root);
        }

        // What the steps did, by target name, in the order they did it.
        sealed class Record { internal readonly List<string> made = new List<string>(); }

        // A step that changes the model's file in three steps, each leaving the rest of its frame to the editor
        // as a wait for a worker does; it fails on the target named.
        sealed class InSteps : ISlicedImporterStep
        {
            readonly Record record;
            readonly string failsOn;
            internal InSteps(Record record, string failsOn = null) { this.record = record; this.failsOn = failsOn; }
            public string Name => FixStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                using var steps = ApplySteps(context, report);
                while (steps.MoveNext()) { }
            }
            public IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report)
            {
                bool over = false;
                try
                {
                    UiJob.RestOfFrame();
                    yield return .3f;
                    if (context.Target.Name == failsOn) throw new InvalidOperationException("the file is locked");
                    UiJob.RestOfFrame();
                    yield return .6f;
                    record.made.Add("fix " + context.Target.Name);
                    report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
                    over = true;
                }
                finally
                {
                    if (!over) report.Add(PrepareLevel.Warning, "'Seat'", "Fix", "stopped before its end");
                }
            }
        }

        sealed class Mark : IPrepareStep
        {
            readonly Record record;
            internal Mark(Record record) { this.record = record; }
            public string Name => ColliderStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                record.made.Add("collider " + context.Target.Name);
                report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            }
        }

        // Changes the model of the target named; what the user does to the scene meanwhile is the test's to say.
        sealed class WhileItsModelChanges : IImporterStep
        {
            readonly Record record;
            readonly Action<PrepareTarget> meanwhile;
            internal WhileItsModelChanges(Record record, Action<PrepareTarget> meanwhile) { this.record = record; this.meanwhile = meanwhile; }
            public string Name => FixStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                record.made.Add("fix " + context.Target.Name);
                report.Add(PrepareLevel.Changed, "'Seat'", ModelRequirements.LightmapUvCheck, "clamped");
                meanwhile(context.Target);
            }
        }

        List<(PrepareTarget target, PrepareChain chain)> Targets(Record record, string failsOn, params string[] names)
            => names.Select(name => (Target(name), new PrepareChain(null, "given", new IPrepareStep[] { new InSteps(record, failsOn), new Mark(record) }))).ToList();

        [Test]
        public void EveryTargetGoesThroughItsChainInItsTurn_TheStepsInStepsGivingTheEditorItsFrames()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            int frames = 0;
            float last = 0f;

            using (var run = PrepareJob.Targets(Targets(record, null, "Bench", "Table"), true, results.Add))
                while (run.MoveNext())
                {
                    Assert.GreaterOrEqual(run.Current, last, "the progress only goes on");
                    Assert.LessOrEqual(run.Current, 1f);
                    last = run.Current;
                    frames++;
                }

            Assert.AreEqual(1f, last, 1e-6f);
            Assert.GreaterOrEqual(frames, 6, "two steps of each target's fix and a frame between the targets");
            CollectionAssert.AreEqual(new[] { "fix Bench", "collider Bench", "fix Table", "collider Table" }, record.made, "a target after another");
            CollectionAssert.AreEqual(new[] { "Bench", "Table" }, results.Select(r => r.Target.Name));
            Assert.IsTrue(results.All(r => r.Applied), string.Join("\n", results));
            Assert.AreEqual("given", results[0].Recipe);
        }

        [Test]
        public void APreview_PlansEveryTargetAndChangesNothing()
        {
            var record = new Record();
            var results = new List<PrepareResult>();

            using (var run = PrepareJob.Targets(Targets(record, null, "Bench", "Table"), false, results.Add))
                while (run.MoveNext()) { }

            CollectionAssert.IsEmpty(record.made);
            Assert.AreEqual(2, results.Count);
            Assert.IsTrue(results.All(r => !r.Applied && r.Changes), string.Join("\n", results));
        }

        [Test]
        public void AnErrorInOneTargetsTurn_IsHandedOver_AndTheTargetsAfterItGoOn()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            var failed = new List<string>();

            using (var run = PrepareJob.Targets(Targets(record, "Bench", "Bench", "Table"), true, results.Add,
                       (target, error) => failed.Add($"{target.Name}: {error.Message}")))
                while (run.MoveNext()) { }

            CollectionAssert.AreEqual(new[] { "Bench: the file is locked" }, failed);
            CollectionAssert.AreEqual(new[] { "fix Table", "collider Table" }, record.made, "the target after it was prepared");
            Assert.AreEqual(2, results.Count, "the target that failed still says how far it came");
            Assert.IsFalse(results[0].Applied, results[0].ToString());
            StringAssert.Contains("stopped before its end", results[0].Refused);
            Assert.IsTrue(results[1].Applied, results[1].ToString());

            // With nobody to hand it to, the error is the run's own: it ends there.
            var alone = new Record();
            Assert.Throws<InvalidOperationException>(() =>
            {
                using var run = PrepareJob.Targets(Targets(alone, "Bench", "Bench", "Table"), true, _ => { });
                while (run.MoveNext()) { }
            });
            CollectionAssert.IsEmpty(alone.made, "the target after it was not reached");
        }

        [Test]
        public void ASceneObjectRemovedBeforeItsTurn_IsLeftOut_AndTheOthersArePrepared()
        {
            var record = new Record();
            var targets = Targets(record, null, "Bench", "Table");
            var results = new List<PrepareResult>();
            Object.DestroyImmediate(targets[0].target.SceneObject);
            LogAssert.Expect(LogType.Warning, new Regex("was removed before its turn"));

            using (var run = PrepareJob.Targets(targets, true, results.Add))
                while (run.MoveNext()) { }

            CollectionAssert.AreEqual(new[] { "Table" }, results.Select(r => r.Target.Name));
            CollectionAssert.AreEqual(new[] { "fix Table", "collider Table" }, record.made);
        }

        // The model's file is written by then: the row says so, by the object's name, and the run goes on.
        [Test]
        public void ASceneObjectRemovedWhileItsModelIsChanged_SaysWhatStands_AndTheOthersArePrepared()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            void Remove(PrepareTarget target) { if (target.Name == "Bench") Object.DestroyImmediate(target.SceneObject); }
            var targets = new[] { "Bench", "Table" }.Select(name => (Target(name), new PrepareChain(null, "given",
                new IPrepareStep[] { new ValidateStep(), new WhileItsModelChanges(record, Remove), new Mark(record) }))).ToList();

            using (var run = PrepareJob.Targets(targets, true, results.Add))
                while (run.MoveNext()) { /* each step does its work */ }

            CollectionAssert.AreEqual(new[] { "fix Bench", "fix Table", "collider Table" }, record.made);
            CollectionAssert.AreEqual(new[] { "Bench", "Table" }, results.Select(r => r.Target.Name), "the object gone keeps its name");
            Assert.IsTrue(results[0].PartlyApplied, results[0].ToString());
            Assert.AreEqual("the model's FBX was changed, the object was not. 'Bench' was removed from the scene while its model was being changed", results[0].Refused);
            StringAssert.StartsWith("not applied", results[0].Steps[2].Skipped);
            Assert.IsTrue(results[1].Applied, results[1].ToString());
        }

        [Test]
        public void AnErrorAfterTheModelWasChanged_StillSaysWhatStands()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            var failed = new List<string>();
            var targets = new List<(PrepareTarget, PrepareChain)> { (Target("Bench"), new PrepareChain(null, "given",
                new IPrepareStep[] { new WhileItsModelChanges(record, _ => { }), new Fails() })) };

            using (var run = PrepareJob.Targets(targets, true, results.Add, (target, error) => failed.Add($"{target.Name}: {error.Message}")))
                while (run.MoveNext()) { /* each step does its work */ }

            CollectionAssert.AreEqual(new[] { "Bench: no such component" }, failed);
            Assert.IsTrue(results.Single().PartlyApplied, results.Single().ToString());
            StringAssert.Contains("stopped before its end", results.Single().Refused);
        }

        // The steps of the object itself change the scene as they go: one made before the error is not told as left out.
        [Test]
        public void AnErrorAfterAStepChangedTheObject_SaysThatStepWasMade()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            var targets = new List<(PrepareTarget, PrepareChain)> { (Target("Bench"), new PrepareChain(null, "given",
                new IPrepareStep[] { new Mark(record), new Fails() })) };

            using (var run = PrepareJob.Targets(targets, true, results.Add, (_, __) => record.made.Add("failed")))
                while (run.MoveNext()) { /* each step does its work */ }

            CollectionAssert.AreEqual(new[] { "collider Bench", "failed" }, record.made);
            var result = results.Single();
            Assert.IsNull(result.Steps[0].Skipped, result.ToString());
            Assert.IsTrue(result.Steps[0].Made, result.ToString());
            StringAssert.StartsWith("not applied", result.Steps[1].Skipped);
            Assert.AreEqual("partly applied: the run was stopped before its end; what was changed by then stays", result.State());
        }

        [Test]
        public void AStepThatFailsAfterAChange_IsToldAsMade()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            var targets = new List<(PrepareTarget, PrepareChain)> { (Target("Bench"), new PrepareChain(null, "given",
                new IPrepareStep[] { new Fails { changesFirst = true } })) };

            using (var run = PrepareJob.Targets(targets, true, results.Add, (_, __) => record.made.Add("failed")))
                while (run.MoveNext()) { /* each step does its work */ }

            CollectionAssert.AreEqual(new[] { "failed" }, record.made);
            var result = results.Single();
            Assert.IsTrue(result.Steps[0].Made, result.ToString());
            Assert.AreEqual("partly applied: the run was stopped before its end; what was changed by then stays", result.State());
        }

        sealed class Fails : IPrepareStep
        {
            public bool changesFirst;
            public string Name => ColliderStep.StepName;
            public string Purpose => "";
            public string SkipReason(PrepareContext context) => null;
            public void Plan(PrepareContext context, PrepareReport report) => report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
            public void Apply(PrepareContext context, PrepareReport report)
            {
                if (changesFirst) report.Add(PrepareLevel.Changed, "'Seat'", "Collider", "added");
                throw new InvalidOperationException("no such component");
            }
        }

        [Test]
        public void AsAJobOfItsOwn_TheEndHearsHowItEndedAndEveryResult_AnErrorLoggedWithTheOthersGoingOn()
        {
            var record = new Record();
            UiJobOutcome? ended = null;
            IReadOnlyList<PrepareResult> heard = null;
            LogAssert.Expect(LogType.Error, new Regex("Bench: preparing it failed; the targets after it go on"));

            CollisionGenerateJobTests.RunToEnd(PrepareJob.Make(PrepareJob.ApplyTitle, Targets(record, "Bench", "Bench", "Table", "Shelf"), true,
                (outcome, results) => { ended = outcome; heard = results; }));

            Assert.AreEqual(UiJobOutcome.Done, ended, "one target's error does not end the job");
            CollectionAssert.AreEqual(new[] { "Bench", "Table", "Shelf" }, heard.Select(r => r.Target.Name));
            CollectionAssert.AreEqual(new[] { false, true, true }, heard.Select(r => r.Applied));
            CollectionAssert.AreEqual(new[] { "fix Table", "collider Table", "fix Shelf", "collider Shelf" }, record.made);
        }

        [Test]
        public void CancelledOnTheWay_TheTargetInFlightSaysHowFarItCame_AndTheRestAreNotReached()
        {
            var record = new Record();
            UiJobOutcome? ended = null;
            IReadOnlyList<PrepareResult> heard = null;
            var job = PrepareJob.Make(PrepareJob.ApplyTitle, Targets(record, null, "Bench", "Table"), true,
                (outcome, results) => { ended = outcome; heard = results; });

            Assert.IsTrue(job.Start(pump: false));
            job.Advance();   // the first target's fix is under way
            Assert.IsNull(ended);
            CollectionAssert.IsEmpty(record.made);
            job.Cancel();
            CollisionGenerateJobTests.Pump(job);

            Assert.AreEqual(UiJobOutcome.Cancelled, ended);
            Assert.AreEqual(1, heard.Count, "the target in flight; the one after it was not reached");
            Assert.AreEqual("Bench", heard[0].Target.Name);
            Assert.IsFalse(heard[0].Applied, heard[0].ToString());
            StringAssert.Contains("stopped before its end", heard[0].Refused);
            CollectionAssert.IsEmpty(record.made, "nothing was changed");
        }

        [Test]
        public void WhileAnotherJobHoldsTheEditor_NothingStarts_AndTheLogSaysWhy()
        {
            var record = new Record();
            var first = PrepareJob.Make(PrepareJob.ApplyTitle, Targets(record, null, "Bench"), true);
            Assert.IsTrue(first.Start(pump: false));
            bool heard = false;
            LogAssert.Expect(LogType.Warning, new Regex("Prepare: Preview was not started: Wait for \"Prepare: Apply\""));

            Assert.IsFalse(PrepareJob.Start(PrepareJob.PreviewTitle, Targets(record, null, "Table"), false, (outcome, results) => heard = true));
            Assert.IsFalse(PrepareJob.Start(PrepareJob.PreviewTitle, Targets(record, null), false), "nothing to prepare starts nothing, and says nothing");

            CollisionGenerateJobTests.Pump(first);
            Assert.IsFalse(heard, "a run that did not start has no end");
            CollectionAssert.AreEqual(new[] { "fix Bench", "collider Bench" }, record.made);
        }

        [Test]
        public void TheRunInALine_SaysHowItEndedAndWhatCameOfTheTargetsItReached()
        {
            var record = new Record();
            var results = new List<PrepareResult>();
            using (var run = PrepareJob.Targets(Targets(record, null, "Bench", "Table"), true, results.Add))
                while (run.MoveNext()) { }

            Assert.AreEqual("[Prepare] Apply from the menu: 2 scene objects, 2 changed.",
                PrepareRunner.RunLine("Apply from the menu", 2, UiJobOutcome.Done, results, false));
            Assert.AreEqual("[Prepare] Apply from the menu, cancelled: 2 of 5 scene objects done, 3 not reached, 2 changed.",
                PrepareRunner.RunLine("Apply from the menu", 5, UiJobOutcome.Cancelled, results, false));
            Assert.AreEqual("[Prepare] Run on First Import: 2 of 3 scene objects done, 1 without a result, 2 changed. See the lines above for the rest.",
                PrepareRunner.RunLine("Run on First Import", 3, UiJobOutcome.Done, results, false));
            Assert.AreEqual("[Prepare] Preview from the menu, stopped by an error: 0 of 1 object done, 1 not reached. Nothing has been changed.",
                PrepareRunner.RunLine("Preview from the menu", 1, UiJobOutcome.Failed, new List<PrepareResult>(), true));
        }
    }
}
