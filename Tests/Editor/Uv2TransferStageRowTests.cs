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
