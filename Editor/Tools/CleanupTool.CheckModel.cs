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
            var (state, words) = Verdict();
            UiStatus.Line(state, words);
        }

        // Every row holds what it read of the model as it is now. A run that was cancelled leaves rows not checked or out of
        // date, and so does a fix or a change of the model: there is no verdict then.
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

        internal (UiState state, string words) Verdict()
        {
            var (errors, observations) = ModelCounts();
            return Verdict(errors, observations, NothingRead != null, meshReport.unreadMeshes.Count);
        }

        /// <summary>
        /// What the checks of a model came to, in one line under Check Model. A model whose meshes could not be checked is
        /// never called sound: <paramref name="hierarchyOnly"/> when its levels hold no mesh the other checks read,
        /// <paramref name="unread"/> the meshes that could not be read.
        /// </summary>
        internal static (UiState state, string words) Verdict(int errors, int observations, bool hierarchyOnly, int unread)
        {
            string found = errors > 0 ? Counted(errors, observations) + ". The open folds below name each one; Fix stands where the tab can repair it."
                : observations > 0 ? "No errors, " + Counted(0, observations) + ": worth a look, often made so on purpose."
                : hierarchyOnly ? "Nothing wrong in the hierarchy." : "Nothing wrong found.";
            var state = errors > 0 ? UiState.Error : observations > 0 ? UiState.Warning : hierarchyOnly ? UiState.Skipped : UiState.Ok;
            if (hierarchyOnly) found += " The other checks had no mesh to read.";
            if (unread == 0) return (state, found);
            string meshes = unread == 1 ? " 1 mesh could not be read and is not checked: see Mesh Data." : $" {UiNumber.Count(unread)} meshes could not be read and are not checked: see Mesh Data.";
            return (errors > 0 ? UiState.Error : UiState.Warning, (errors + observations > 0 ? found : "Nothing wrong found in the rest.") + meshes);
        }

        void StartCheckModel()
        {
            RunMeshJob(new UiJob("Check the model").InSlices("Reading the objects", CheckObjectSteps).InSlices("Reading meshes", ScanMeshSteps)
                .Then((outcome, error) => { if (outcome == UiJobOutcome.Done) OpenFoundFolds(); }), "Check the model");
        }

        // The checks of the objects and the files' settings, one a step. The mesh rows are out of date until the stage after
        // this one has read them: a run cancelled here leaves no verdict of the run before.
        IEnumerator<float> CheckObjectSteps()
        {
            if (meshReport != null) MarkStale(AllMeshChecks, null);
            UiJob.Doing("the hierarchy");
            ScanScene();
            yield return .2f;
            UiJob.Doing("the colliders");
            ScanColliders();
            yield return .4f;
            UiJob.Doing("the materials");
            ScanMaterials();
            yield return .6f;
            UiJob.Doing("the import settings");
            ScanImportSettings();
            yield return .8f;
            UiJob.Doing("what can be split or merged");
            ScanSplitMerge();
            yield return 1f;
        }

        // A fold that found nothing stays as the user left it.
        void OpenFoundFolds()
        {
            OpenFold("Hierarchy", HierarchyCounts());
            OpenFold("Materials", MaterialCounts());
            OpenFold("MeshData", MeshCounts(), meshReport != null && meshReport.unreadMeshes.Count > 0);
            OpenFold("ImportSettings", ImportCounts());
        }

        static void OpenFold(string group, (int errors, int observations) counts, bool unread = false)
        {
            if (unread || counts.errors + counts.observations > 0) UiFolds.Set(FoldKey + group, true);
        }
    }
}
