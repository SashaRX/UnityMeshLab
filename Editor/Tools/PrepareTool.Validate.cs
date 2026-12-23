// PrepareTool.Validate.cs — Assets ▸ Mesh Lab ▸ Validate Models and its twin under Tools: the selected models and
// prefabs checked against the requirements of the recipe each takes, as the first step of Prepare checks them (the
// default requirements where no recipe takes the model, and the result says so). Nothing else of the recipe runs and
// nothing is changed. The answer is shown in the Prepare tab, with each finding's hint, and stands in the Console too.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PrepareTool
    {
        const string ValidateMenu = "Assets/Mesh Lab/Validate Models";
        const string ValidateToolsMenu = "Tools/Mesh Lab/Validate Models";
        // How long an ask waits for the tab to be shown (the window may be opening), in seconds: a tab opened later was opened for something else.
        const double AskStands = 10.0;

        static List<string> asked;
        static double askedAt;

        static IEnumerable<string> SelectedModels() => ModelSelection.Paths(path
            => AssetImporter.GetAtPath(path) is ModelImporter || path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase), original: false);

        [MenuItem(ValidateMenu, true)]
        [MenuItem(ValidateToolsMenu, true)]
        static bool CanValidateSelection() => SelectedModels().Any();

        [MenuItem(ValidateMenu, false, 2000)]
        [MenuItem(ValidateToolsMenu, false, 20)]
        static void ValidateSelection()
        {
            var paths = SelectedModels().ToList();
            // The tab is hidden in this project: the results go to the Console alone.
            if (MeshLabProjectSettings.Instance.disabledToolIds?.Contains(Id) == true)
            {
                PrepareJob.Start(ValidateTitle, Checks(paths), false, (outcome, results) =>
                    UvtLog.Info($"[{PrepareRunner.Tag}] {PrepareSummary.Headline("Validate", paths.Count, outcome, results, true)}"));
                return;
            }
            asked = paths;
            askedAt = EditorApplication.timeSinceStartup;
            UvToolHub.OpenWithTool(Id);
            shown?.TakeValidation();
        }

        const string ValidateTitle = "Prepare: Validate";

        // The menu's ask, run by the tab once it is shown.
        void TakeValidation()
        {
            var paths = TakeAsked();
            if (paths != null) Later(() => RunOver(Checks(paths), "Validate", false, leftOut, whole: false));
        }

        // The models the menu asked for a moment ago, once; null for none, or an ask no longer meant.
        static List<string> TakeAsked()
        {
            var paths = asked;
            asked = null;
            return EditorApplication.timeSinceStartup - askedAt > AskStands ? null : paths;
        }

        // Each model with a chain of the one step: its recipe's requirements, whether or not the recipe has Validate on.
        static List<(PrepareTarget target, PrepareChain chain)> Checks(IEnumerable<string> paths)
            => paths.Select(PrepareTarget.ForAsset).Where(target => target != null).Select(target => (target, CheckOnly(PrepareRunner.Chain(target)))).ToList();

        /// <summary>The check of <paramref name="chain"/>'s recipe alone; by the default requirements, said in the match, when it has none.</summary>
        internal static PrepareChain CheckOnly(PrepareChain chain)
            => new PrepareChain(chain.Recipe, chain.Recipe != null ? chain.Match : "No recipe takes it: checked by the default requirements",
                new IPrepareStep[] { new ValidateStep(chain.Recipe?.requirements) });
    }
}
