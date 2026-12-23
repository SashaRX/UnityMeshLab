// Uv2Step.cs — the UV2 step, after LOD and before Collision: a model whose lightmap UV UV2 Transfer has not made gets
// it made by UV2 Transfer's Full Pipeline (the source LOD repacked, the other levels given their UV by transfer) and
// applied, so a model the LOD step gave levels has one lightmap layout across them. Off in a recipe until it is turned on.
//
// The making is UV2 Transfer's own (UvTransferWorkflow.MakeForModel: the same pipeline, with the settings saved with
// the model when it has them, and the same Apply UV2), on an instance of the model in a preview scene. A model whose
// sidecar holds UV2 entries, from the tab or an earlier run, is left as it is: a second run changes nothing. To make
// it again, use UV2 Transfer. With sidecars off (Sidecar UV2 Mode) Apply keeps the new UV2 for one import only: the
// step says so, and every run makes it again.
//
// It takes seconds, so it runs in steps (ISlicedImporterStep): in a job's run (the Prepare tab, the Prepare menu
// items, a recipe's Run on First Import: PrepareJob) the pipeline runs as the tab's Run Full Pipeline runs it, its packs and
// transfers on workers, and Apply, an import, is one step. In batch mode the same runs in the call. One call in the
// editor itself (PrepareRunner.Apply from code) would hold it for those seconds: there the step makes nothing and
// says where to run it.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class Uv2Step : ISlicedImporterStep
    {
        internal const string StepName = "UV2";
        const string Check = "UV2";

        /// <summary>Makes a model's lightmap UV and applies it, in steps; <see cref="UvTransferWorkflow.MakeForModel"/> unless a test gives another.</summary>
        internal delegate IEnumerator<float> Maker(string modelPath, bool sliced, Action<ModelUv2> over);

        readonly Maker make;
        readonly Func<string, bool> has;
        readonly Func<bool> kept;
        readonly Func<string, bool> importedAfter;

        /// <param name="make">The making; UV2 Transfer's when null. One given (a test's) also runs in one call in the editor.</param>
        /// <param name="has">Whether a model has a lightmap UV UV2 Transfer made; read from its sidecar when null.</param>
        /// <param name="kept">Whether sidecars keep the new UV2 for every import; the project's setting when null.</param>
        /// <param name="importedAfter">
        /// Whether a step after this one imports the model again (the Collision step, for a model it makes collision for);
        /// with sidecars off that import would undo the new UV2, so it is not made. Null: no step after it does.
        /// </param>
        internal Uv2Step(Maker make = null, Func<string, bool> has = null, Func<bool> kept = null, Func<string, bool> importedAfter = null)
        {
            this.importedAfter = importedAfter;
            this.make = make;
            this.has = has ?? ModelUv2.Has;
            this.kept = kept ?? (() => ModelUv2.Kept);
        }

        public string Name => StepName;

        /// <summary>Whether a step after this one was named as importing the model again (a test's look at a recipe).</summary>
        internal bool ImportedAfterSet => importedAfter != null;

        public string Purpose => "Makes the lightmap UV as Run Full Pipeline of UV2 Transfer does, for a model it has not made one for: LOD0 gets a new layout, "
            + "the other LODs take it over. A model that has one from UV2 Transfer stays as it is.";

        public string SkipReason(PrepareContext context)
        {
            string model = context.Target.ModelPath;
            if (model == null) return "it is not made from a model: there is no file to give a lightmap UV";
            if (!model.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return "only an FBX model takes a lightmap UV from UV2 Transfer";
            return null;
        }

        public void Plan(PrepareContext context, PrepareReport report) => Needed(context.Target.ModelPath, report, true);

        public void Apply(PrepareContext context, PrepareReport report)
        {
            // One call in the editor would hold it while the pipeline runs: seconds a model.
            if (make == null && !Application.isBatchMode)
            {
                string model = context.Target.ModelPath;
                if (Needed(model, report, false))
                    report.Add(PrepareLevel.Warning, Subject(model), Check,
                        "not made here: the pipeline takes seconds, and this run is one call that would hold the editor for them. "
                        + "Apply from the Prepare tab or Tools ▸ Mesh Lab ▸ Prepare ▸ Apply, which make it in the background, or in a batch run");
                return;
            }
            using var steps = Run(context, report, false);
            while (steps.MoveNext()) { /* one call: nothing draws between the steps */ }
        }

        public IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report) => Run(context, report, true);

        // Whether the model takes a lightmap UV, or false with the line that says why not. planned: also the line that says what will be made.
        bool Needed(string model, PrepareReport report, bool planned)
        {
            if (has(model))
            {
                report.Add(PrepareLevel.Unchanged, Subject(model), Check, "the model has a lightmap UV made by UV2 Transfer (its sidecar): it stays as it is");
                return false;
            }
            if (!kept() && importedAfter != null && importedAfter(model))
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check,
                    "not made: sidecars are off (Sidecar UV2 Mode), so the new UV2 would last one import only, and the Collision step "
                    + "after this one imports the model again. Turn Sidecar UV2 Mode on, or make the collision first (a run with UV2 off), then the UV2");
                return false;
            }
            if (planned)
                report.Add(PrepareLevel.Changed, Subject(model), Check, "no lightmap UV made by UV2 Transfer: the Full Pipeline makes one and applies it"
                    + (kept() ? "" : "; with sidecars off it lasts until the model is imported again"));
            return true;
        }

        IEnumerator<float> Run(PrepareContext context, PrepareReport report, bool sliced)
        {
            string model = context.Target.ModelPath;
            if (!Needed(model, report, false)) yield break;
            // What the steps before changed in the importer is imported first: the UV is made of the model as it is then.
            context.ImportPending();
            var maker = make ?? UvTransferWorkflow.MakeForModel;
            ModelUv2 made = null;
            bool over = false;
            try
            {
                using (var steps = maker(model, sliced, result => made = result))
                    while (steps.MoveNext())
                        if (sliced) yield return steps.Current;
                over = true;
            }
            finally
            {
                if (!over)
                    report.Add(PrepareLevel.Warning, Subject(model), Check,
                        "the making stopped before its end (Cancel, or an error in the Console); the model is as it was");
            }
            Report(model, made, report);
        }

        void Report(string model, ModelUv2 made, PrepareReport report)
        {
            if (made == null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, "no lightmap UV was made (see the Console); the model is as it was");
                return;
            }
            var lines = new List<string>();
            if (made.repacked > 0) lines.Add($"{MeshValidation.Plural(made.repacked, "mesh", "meshes")} of the source LOD repacked");
            if (made.transferred > 0) lines.Add($"{MeshValidation.Plural(made.transferred, "mesh", "meshes")} of the other levels transferred");
            if (made.overlapsFixed > 0) lines.Add($"{MeshValidation.Plural(made.overlapsFixed, "overlap", "overlaps")} fixed by the transfer");
            lines.AddRange(made.notes);
            if (!made.applied)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, $"no lightmap UV was applied: {made.refusal ?? "see the Console"}; the model is as it was", lines);
                return;
            }
            report.Add(PrepareLevel.Changed, Subject(model), Check, "lightmap UV made by UV2 Transfer's Full Pipeline and applied", lines);
            if (made.shellsRejected > 0)
                report.Add(PrepareLevel.Warning, Subject(model), Check,
                    $"{MeshValidation.Plural(made.shellsRejected, "UV island", "UV islands")} the transfer could not place read one texel of the lightmap: "
                    + "look at the model in UV2 Transfer before baking");
            if (!kept())
                report.Add(PrepareLevel.Warning, Subject(model), Check,
                    "sidecars are off (Sidecar UV2 Mode): the new UV2 lasts until the model is imported again, and the next run makes it again");
        }

        static string Subject(string model) => $"'{model}'";
    }
}
