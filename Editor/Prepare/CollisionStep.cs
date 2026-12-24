// CollisionStep.cs — the Collision step, after Materials and before Colliders: a model with no collision
// gets it made and written into its FBX, so the Colliders step after it finds the `_COL` nodes to make
// colliders of. Off in a recipe until it is turned on.
//
// By what it is made: the plan saved with the model (the Collision tab's, in the sidecar) when it sets
// anything; else a plan of the recipe's kind of object (a CollisionPresets preset of the plan of parts:
// Static Prop, Architecture, Rubble, Dynamic Prop, Dynamic Simple). A model that has collision, made by hand
// or by an earlier save, is left as it is: the step only fills what is missing, and a second run changes
// nothing. To make a model's collision again, use the Collision tab.
//
// The making is the Collision tab's own (ModelCollision.Make: the same parts, the same cache, the
// same save as Overwrite FBX), on an instance of the model in a preview scene. It takes seconds, so it runs
// in steps (ISlicedImporterStep): in a job's run (the Prepare tab, the Prepare menu items, a recipe's Run on
// First Import: PrepareJob) the parts are built and the FBX is read on workers, the editor drawing meanwhile, and only
// the write with its import is one step. In batch mode the same runs in the call. One call in the editor itself
// (PrepareRunner.Apply from code) would hold it for those seconds: there the step makes nothing and says where
// to run it.
//
// It changes the model's file, whichever target the run prepares (a model, or a prefab or a scene object
// made from one: every object made from the model follows; the file's change has no Undo).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CollisionStep : ISlicedImporterStep
    {
        internal const string StepName = "Collision";
        const string Check = "Collision";

        /// <summary>The kind of object a recipe starts with.</summary>
        internal const string DefaultKind = "Static Prop";

        readonly string kind;
        readonly ModelCollision.Maker make;
        readonly Func<string, string> collisionOf;
        readonly Func<string, CollisionPlan.Model> savedPlan;
        // Why the plan says that no collision can be made; null when it promises it.
        string refused;

        /// <param name="kind">The kind of object a model with no saved plan is made as: a preset of the plan of parts, by name.</param>
        /// <param name="make">The making; the Collision tab's when null. One given (a test's) also runs in one call in the editor.</param>
        /// <param name="collisionOf">The collision node a model has, or null; read from the model asset when null.</param>
        /// <param name="savedPlan">The plan saved with a model, or null; read from its sidecar when null.</param>
        internal CollisionStep(string kind = null, ModelCollision.Maker make = null, Func<string, string> collisionOf = null,
            Func<string, CollisionPlan.Model> savedPlan = null)
        {
            this.kind = string.IsNullOrWhiteSpace(kind) ? DefaultKind : kind.Trim();
            this.make = make;
            this.collisionOf = collisionOf ?? (model => ModelCollision.Has(model, out string node) ? node : null);
            this.savedPlan = savedPlan ?? SidecarStore.CollisionPlanOf;
        }

        public string Name => StepName;

        public string Purpose => "Makes collision for a model that has none and writes it into its FBX: as set up for the model in the Collision tab, "
            + "else as the recipe's Kind of Object. A model with collision stays as it is.";

        public string SkipReason(PrepareContext context)
        {
            string model = context.Target.ModelPath;
            if (model == null) return "it is not made from a model: there is no file to give collision";
            if (!model.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return "only an FBX file can take collision";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return null;
#else
            return "the FBX Exporter package is not installed: the file cannot be written";
#endif
        }

        public void Plan(PrepareContext context, PrepareReport report) => Choose(context, report, true, out _);

        public void Apply(PrepareContext context, PrepareReport report)
        {
            // One call in the editor would hold it while the parts are built: seconds a model.
            if (make == null && !Application.isBatchMode)
            {
                string model = context.Target.ModelPath;
                if (Choose(context, report, false, out _) != null)
                    report.Add(PrepareLevel.Warning, Subject(model), Check,
                        "not made here: making a collider takes seconds, and this run is one call that would hold the editor for them. "
                        + "Apply from the Prepare tab or Tools ▸ Mesh Lab ▸ Prepare ▸ Apply, which make it in the background, or in a batch run");
                return;
            }
            using var steps = Run(context, report, false);
            while (steps.MoveNext()) { /* one call: nothing draws between the steps */ }
        }

        public IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report) => Run(context, report, true);

        // What the model is made by, or null with the line that says why nothing is made (it has collision, the
        // recipe names no kind, the model cannot take it). planned: also the line that says what will be made.
        CollisionPlan.Model Choose(PrepareContext context, PrepareReport report, bool planned, out string from)
        {
            from = null;
            string model = context.Target.ModelPath;
            string has = collisionOf(model);
            if (has != null)
            {
                report.Add(PrepareLevel.Unchanged, Subject(model), Check, $"the model has collision ('{has}'): it stays as it is");
                return null;
            }
            var plan = CollisionPresets.PlanFor(savedPlan(model), kind, out bool fromSaved);
            if (plan == null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check,
                    $"no collision, and none is made: the recipe's kind of object '{kind}' is none of {string.Join(", ", CollisionPresets.Kinds)}");
                return null;
            }
            // Said before the run as a warning, not after it as a promise that was not kept. The run keeps to it, also when a
            // step before it has changed the model so that collision could be made: nobody was told that the file is written.
            if (planned) refused = ModelCollision.Refusal(model, plan, context.RootMeshGetsNode);
            if (refused != null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, $"no collision, and none can be made: {refused}");
                return null;
            }
            from = fromSaved && CollisionPlan.IsSurface(plan)
                ? $"as one surface for each mesh, as set up for the model ({MeshValidation.Plural(plan.surface.triangles, "triangle", "triangles")} a mesh)"
                : fromSaved
                ? $"by the plan saved with the model ({MeshValidation.Plural(plan.rows.Count, "row", "rows")}, {Body(plan.target)})"
                : $"as {CollisionPresets.Kind(kind).name}, the recipe's kind of object ({Body(plan.target)})";
            if (planned) report.Add(PrepareLevel.Changed, Subject(model), Check, $"no collision: it is made {from} and written into the FBX");
            return plan;
        }

        IEnumerator<float> Run(PrepareContext context, PrepareReport report, bool sliced)
        {
            string model = context.Target.ModelPath;
            var plan = Choose(context, report, false, out string from);
            if (plan == null) yield break;
            // What the steps before changed in the importer is imported first: the collider is made of the model as it is then.
            context.ImportPending();
            var maker = make ?? ModelCollision.Make;
            if (maker == null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, "not made: the Collision tab's making is not loaded");
                yield break;
            }
            ModelCollision made = null;
            bool over = false;
            try
            {
                using (var steps = maker(model, plan, sliced, result => made = result))
                    while (steps.MoveNext())
                        if (sliced) yield return steps.Current;
                over = true;
            }
            finally
            {
                if (!over)
                    report.Add(PrepareLevel.Warning, Subject(model), Check,
                        "the making stopped before its end (Cancel, or an error in the Console); unless the Console says the FBX was written, the model is as it was");
            }
            Report(model, from, made, report);
        }

        static void Report(string model, string from, ModelCollision made, PrepareReport report)
        {
            if (made == null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, "no collision was made (see the Console); the model is as it was");
                return;
            }
            var lines = made.parts.Where(part => !CollisionReport.Failed(part)).Select(CollisionReport.Headline).ToList();
            if (made.written)
                report.Add(PrepareLevel.Changed, Subject(model), Check,
                    $"collision made {from}: {MeshValidation.Plural(made.colliders, "collider mesh", "collider meshes")}, "
                    + $"{MeshValidation.Plural(made.triangles, "triangle", "triangles")}, written into the FBX", lines);
            else
                report.Add(PrepareLevel.Warning, Subject(model), Check, $"no collision was written: {made.refusal ?? "see the Console"}; the model is as it was", lines);
            foreach (var part in made.parts.Where(CollisionReport.Failed))
                report.Add(PrepareLevel.Warning, $"'{part.Name}'", Check, $"not built: {part.error}");
            if (made.written && made.budget != null && made.budget.Over)
                report.Add(PrepareLevel.Warning, Subject(model), Check, CollisionReport.Line(made.budget));
        }

        /// <summary>Whether the step would make collision for the model, writing and importing its FBX: it has none yet.</summary>
        internal static bool Makes(string modelPath) => !ModelCollision.Has(modelPath, out _);

        static string Subject(string model) => $"'{model}'";

        static string Body(CollisionPlan.Target target) => target == CollisionPlan.Target.Dynamic ? "a body that moves" : "a body that stands still";
    }
}
