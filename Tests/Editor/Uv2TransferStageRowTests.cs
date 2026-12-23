using System.Reflection;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The UV2 Transfer tab draws its pipeline as the shared layer's stage rows (Editor/Uv/UvTransferWorkflow.Panel.cs):
    /// numbered, a state each, and a result older than its stage's settings out of date.
    /// </summary>
    public class Uv2TransferStageRowTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        static UiStage Stage(UvTransferWorkflow workflow, int n) =>
            (UiStage)typeof(UvTransferWorkflow).GetMethod("Stage", Private).Invoke(workflow, new object[] { n });

        static UvTransferWorkflow Workflow(UvToolContext context)
        {
            var workflow = new LightmapTransferTool();
            typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, context);
            return workflow;
        }

        static void SetOutcome(UvTransferWorkflow workflow, int n, string status)
        {
            var outcome = (System.Array)typeof(UvTransferWorkflow).GetField("stageOutcome", Private).GetValue(workflow);
            outcome.SetValue(System.Enum.Parse(outcome.GetType().GetElementType(), status), n);
        }

        static void NoteSettings(UvTransferWorkflow workflow, int n)
        {
            var settings = (string[])typeof(UvTransferWorkflow).GetField("stageSettingsAtRun", Private).GetValue(workflow);
            settings[n] = (string)typeof(UvTransferWorkflow).GetMethod("StageSettings", Private).Invoke(workflow, new object[] { n });
        }

        [Test]
        public void TheFiveStagesAreNumberedRowsNotRunYet()
        {
            var workflow = Workflow(new UvToolContext { RepackResolutionMode = ResolutionMode.Manual, AtlasResolution = 1024 });
            for (int n = 1; n <= 5; n++)
            {
                var stage = Stage(workflow, n);
                Assert.AreEqual(n, stage.Number);
                Assert.AreEqual(UiState.NotRun, stage.State, stage.Title);
                Assert.IsNull(stage.Progress, stage.Title);
                StringAssert.StartsWith(n + "  ", UiStageRow.HeaderText(stage));
            }
            StringAssert.Contains("1024 px", UiStageRow.HeaderText(Stage(workflow, 4)), "Repack says its atlas size");
        }

        [Test]
        public void ARepackOlderThanItsSettingsIsOutOfDateAndSoIsTheTransfer()
        {
            var context = new UvToolContext { AtlasResolution = 1024 };
            var workflow = Workflow(context);
            foreach (int n in new[] { 4, 5 })
            {
                SetOutcome(workflow, n, "Success");
                NoteSettings(workflow, n);
                Assert.AreEqual(UiState.Ok, Stage(workflow, n).State);
            }

            context.ShellPaddingPx += 2;
            Assert.AreEqual(UiState.Stale, Stage(workflow, 4).State);
            Assert.AreEqual(UiState.Stale, Stage(workflow, 5).State, "Transfer takes Repack's atlas");
            StringAssert.EndsWith("(settings changed)", UiStageRow.HeaderText(Stage(workflow, 4)));

            NoteSettings(workflow, 5);
            Assert.AreEqual(UiState.Stale, Stage(workflow, 5).State, "Transfer only takes the out-of-date atlas as it is");

            context.ShellPaddingPx -= 2;
            NoteSettings(workflow, 5);
            context.LodsShareLod0Lightmap = !context.LodsShareLod0Lightmap;
            Assert.AreEqual(UiState.Ok, Stage(workflow, 4).State, "A Transfer setting leaves Repack as it is");
            Assert.AreEqual(UiState.Stale, Stage(workflow, 5).State);
        }

        static System.Threading.Tasks.Task RunAlone(UvTransferWorkflow workflow, int n, System.Threading.Tasks.Task run) =>
            (System.Threading.Tasks.Task)typeof(UvTransferWorkflow).GetMethod("RunStageRecorded", Private)
                .Invoke(workflow, new object[] { n, (System.Func<System.Threading.Tasks.Task>)(() => run) });

        [Test]
        public void AStageRunAloneThatLeavesNoResultIsNeverOk()
        {
            var context = new UvToolContext { AtlasResolution = 1024 };
            var workflow = Workflow(context);
            foreach (int n in new[] { 4, 5 })
            {
                SetOutcome(workflow, n, "Success");
                NoteSettings(workflow, n);
            }
            context.ShellPaddingPx += 2;

            // A Repack only cancelled after its new settings: the old atlas is gone, no new one came.
            Assert.IsTrue(RunAlone(workflow, 4, System.Threading.Tasks.Task.CompletedTask).IsCompleted);
            Assert.AreEqual(UiState.NotRun, Stage(workflow, 4).State, "a cancelled Repack holds no atlas");

            context.HasTransfer = true;
            Assert.AreEqual(UiState.Stale, Stage(workflow, 5).State, "a Transfer from the atlas before the Repack is out of date");
            context.HasTransfer = false;
            Assert.AreEqual(UiState.NotRun, Stage(workflow, 5).State);

            var failed = RunAlone(workflow, 4, System.Threading.Tasks.Task.FromException(new System.InvalidOperationException("pack failed")));
            Assert.IsTrue(failed.IsFaulted, "the error still reaches the pipeline's log");
            Assert.AreEqual(UiState.Error, Stage(workflow, 4).State);

            // A Repack that fails with its settings unchanged still drops the atlas a Transfer was made from.
            SetOutcome(workflow, 5, "Success");
            NoteSettings(workflow, 5);
            context.HasTransfer = true;
            RunAlone(workflow, 4, System.Threading.Tasks.Task.FromException(new System.InvalidOperationException("pack failed")));
            Assert.AreEqual(UiState.Stale, Stage(workflow, 5).State, "a failed Repack leaves no Transfer OK");
        }

        [Test]
        public void AMeshIncludedAfterTheRunDatesItsStageButACopySetAsideDoesNot()
        {
            var context = new UvToolContext { AtlasResolution = 1024 };
            var source = new MeshEntry { lodIndex = 0, include = true };
            var target = new MeshEntry { lodIndex = 1, include = true };
            var later = new MeshEntry { lodIndex = 1, include = false };
            var copy = new MeshEntry { lodIndex = 0, include = true };
            context.MeshEntries.AddRange(new[] { source, target, later, copy });
            var workflow = Workflow(context);
            var setAside = typeof(UvTransferWorkflow).GetField("setAsideCopies", Private);

            // A full run sets the copy aside while it takes the settings, then includes it again.
            copy.include = false;
            setAside.SetValue(workflow, new System.Collections.Generic.HashSet<MeshEntry> { copy });
            foreach (int n in new[] { 4, 5 })
            {
                SetOutcome(workflow, n, "Success");
                NoteSettings(workflow, n);
            }
            copy.include = true;
            setAside.SetValue(workflow, null);
            Assert.AreEqual(UiState.Ok, Stage(workflow, 4).State, "the copy the run set aside is no change");
            Assert.AreEqual(UiState.Ok, Stage(workflow, 5).State);

            later.include = true;
            Assert.AreEqual(UiState.Ok, Stage(workflow, 4).State, "a target LOD's mesh leaves Repack as it is");
            Assert.AreEqual(UiState.Stale, Stage(workflow, 5).State, "a target mesh included after the Transfer has no UV2 from it");
        }

        [Test]
        public void ResettingTheWorkingCopiesForgetsEveryStage()
        {
            var workflow = Workflow(new UvToolContext());
            for (int n = 1; n <= 5; n++)
            {
                SetOutcome(workflow, n, "Success");
                NoteSettings(workflow, n);
            }
            var reverse = typeof(UvTransferWorkflow).GetField("reverseSummary", Private);
            reverse.SetValue(workflow, "1 atlas");
            var separated = (System.Collections.Generic.HashSet<int>)typeof(UvTransferWorkflow).GetField("lastSymmetrySplitLods", Private).GetValue(workflow);
            separated.Add(0);
            typeof(UvTransferWorkflow).GetMethod("ForgetStageOutcomes", Private).Invoke(workflow, null);
            for (int n = 1; n <= 5; n++)
                Assert.AreEqual(UiState.NotRun, Stage(workflow, n).State, "stage " + n);
            Assert.IsNull(reverse.GetValue(workflow), "the Reverse UV fold says nothing of a result that is gone");
            Assert.IsEmpty(separated);
        }

        [Test]
        public void AFailedOrSkippedStageSaysSo()
        {
            var workflow = Workflow(new UvToolContext());
            SetOutcome(workflow, 2, "Failed");
            SetOutcome(workflow, 3, "Skipped");
            SetOutcome(workflow, 1, "Running");
            Assert.AreEqual(UiState.Error, Stage(workflow, 2).State);
            Assert.AreEqual(UiState.Skipped, Stage(workflow, 3).State);
            Assert.AreEqual(UiState.Running, Stage(workflow, 1).State);
            Assert.IsNotNull(Stage(workflow, 1).Progress, "a running stage draws its progress on its button");
        }
    }
}
