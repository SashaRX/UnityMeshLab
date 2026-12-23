// CleanupTool.CheckModel.cs — the tab's first button: every check of the four folds in one run,
// the folds with findings opened after it, and one line that says what the model came to.

using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        const string CheckModelLabel = "Check Model";
        const string CheckModelTooltip = "Runs every check below: hierarchy, materials, mesh data and import settings. Reads and changes nothing. " +
            "The folds with something found open by themselves.";

        void DrawCheckModel()
        {
            if (UiActions.Primary(CheckModelLabel, CheckModelTooltip, UiJob.BusyReason, UiRole.Check)) Later(StartCheckModel);
            if (!EveryCheckRan) return;
            var (errors, observations) = ModelCounts();
            UiStatus.Line(errors > 0 ? UiState.Error : observations > 0 ? UiState.Warning : UiState.Ok, ModelWords(errors, observations));
        }

        // A run that was cancelled leaves the model without a verdict, and so does a row that is out of date after a fix.
        bool EveryCheckRan => sceneIssues != null && colliderIssues != null && materialIssues != null && importIssues != null
            && meshReport != null && System.Array.TrueForAll(AllMeshChecks, check => StateOf(check) == CheckState.Checked);

        (int errors, int observations) ModelCounts()
        {
            int errors = 0, observations = 0;
            foreach (var counts in new[] { HierarchyCounts(), MaterialCounts(), MeshCounts(), ImportCounts() })
            {
                errors += counts.errors;
                observations += counts.observations;
            }
            return (errors, observations);
        }

        /// <summary>What the checks of a model came to, in one line under Check Model.</summary>
        internal static string ModelWords(int errors, int observations)
        {
            if (errors == 0 && observations == 0) return "Nothing wrong found.";
            return errors > 0 ? Counted(errors, observations) + ". Each line below says what is wrong and what Fix does."
                : "No errors, " + Counted(0, observations) + ": worth a look, but it may be meant.";
        }

        void StartCheckModel()
        {
            RunMeshJob(new UiJob("Check the model").InSlices("Reading the objects", CheckObjectSteps).InSlices("Reading meshes", ScanMeshSteps)
                .Then((outcome, error) => { if (outcome == UiJobOutcome.Done) OpenFoundFolds(); }), "Check the model");
        }

        // The checks that read no vertices, one a step.
        IEnumerator<float> CheckObjectSteps()
        {
            ScanScene();
            yield return .2f;
            ScanColliders();
            yield return .4f;
            ScanMaterials();
            yield return .6f;
            ScanImportSettings();
            yield return .8f;
            ScanSplitMerge();
            yield return 1f;
        }

        // A fold that found nothing stays as the user left it.
        void OpenFoundFolds()
        {
            OpenFold("Hierarchy", HierarchyCounts());
            OpenFold("Materials", MaterialCounts());
            OpenFold("MeshData", MeshCounts());
            OpenFold("ImportSettings", ImportCounts());
        }

        static void OpenFold(string group, (int errors, int observations) counts)
        {
            if (counts.errors + counts.observations > 0) UiFolds.Set(FoldKey + group, true);
        }
    }
}
