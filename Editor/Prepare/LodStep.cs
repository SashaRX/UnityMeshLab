// LodStep.cs — the LOD step, after Materials and before UV2: a model with no LOD levels gets them made by LOD Gen's
// core and written into its FBX, so the UV2 step after it transfers the lightmap UV to them and the Collision step
// finds the model whole. Off in a recipe until it is turned on.
//
// The levels are LOD Gen's (ModelLods.Make: the same core, its ceilings and pixel errors, the hub's save as Overwrite
// FBX writes it), on an instance of the model in a preview scene. A model that has levels, made by hand or by an
// earlier run, is left as it is: the step only fills what is missing, and a second run changes nothing. To make a
// model's levels again, use LOD Gen.
//
// It takes seconds, so it runs in steps (ISlicedImporterStep): in a job's run (the Prepare tab, the Prepare menu
// items, a recipe's Run on First Import: PrepareJob) the levels are made and the FBX is read on workers, the editor drawing
// meanwhile, and only the write with its import is one step. In batch mode the same runs in the call. One call in
// the editor itself (PrepareRunner.Apply from code) would hold it for those seconds: there the step makes nothing
// and says where to run it.
//
// It changes the model's file, whichever target the run prepares (a model, or a prefab or a scene object made from
// one: every object made from the model follows; the file's change has no Undo).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class LodStep : ISlicedImporterStep
    {
        internal const string StepName = "LOD";
        const string Check = "LOD", NamesCheck = "LOD0 name";

        /// <summary>Makes a model's levels by its settings, in steps; <see cref="ModelLods.Make"/> unless a test gives another.</summary>
        internal delegate IEnumerator<float> Maker(string modelPath, LodPipelineOps.Options options, bool sliced, Action<ModelLods> over);

        readonly int count;
        readonly Maker make;
        readonly Func<string, int> levelsOf;
        // Why the plan says that no levels can be made; null when it promises them.
        string refused;

        /// <param name="count">The levels made after LOD0, 1 to 4.</param>
        /// <param name="make">The making; LOD Gen's when null. One given (a test's) also runs in one call in the editor.</param>
        /// <param name="levelsOf">The levels a model has (1 with none); read from the model asset when null.</param>
        internal LodStep(int count = ModelLods.DefaultCount, Maker make = null, Func<string, int> levelsOf = null)
        {
            this.count = Mathf.Clamp(count, 1, 4);
            this.make = make;
            this.levelsOf = levelsOf ?? (model => { ModelLods.Has(model, out int levels); return levels; });
        }

        public string Name => StepName;

        public string Purpose => "Makes LODs for a model that has none, as LOD Gen does, and writes them into its FBX. A model with LODs stays as it is.";

        public string SkipReason(PrepareContext context)
        {
            string model = context.Target.ModelPath;
            if (model == null) return "it is not made from a model: there is no file to add LODs to";
            if (!model.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return "only an FBX file can take LODs";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return null;
#else
            return "the FBX Exporter package is not installed: the file cannot be written";
#endif
        }

        public void Plan(PrepareContext context, PrepareReport report) => Needed(context, report, true);

        public void Apply(PrepareContext context, PrepareReport report)
        {
            // One call in the editor would hold it while the levels are made: seconds a model.
            if (PrepareMaking.NeedsAJob(make))
            {
                string model = context.Target.ModelPath;
                if (Needed(context, report, false))
                    report.Add(PrepareLevel.Warning, Subject(model), Check,
                        "not made here: making LODs takes seconds, and this run is one call that would hold the editor for them. "
                        + "Apply from the Prepare tab or Tools ▸ Mesh Lab ▸ Prepare ▸ Apply, which make them in the background, or in a batch run");
                return;
            }
            using var steps = Run(context, report, false);
            while (steps.MoveNext()) { /* one call: nothing draws between the steps */ }
        }

        public IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report) => Run(context, report, true);

        // Whether the model takes levels, or false with the line that says why not. planned: also the line that says what will be made.
        bool Needed(PrepareContext context, PrepareReport report, bool planned)
        {
            string model = context.Target.ModelPath;
            int has = levelsOf(model);
            if (has > 1)
            {
                report.Add(PrepareLevel.Unchanged, Subject(model), Check, $"the model has {has} LODs: it stays as it is");
                return false;
            }
            // Said before the run as a warning, not after it as a promise that was not kept. The run keeps to it, also when a
            // step before it has changed the model so that levels could be made: nobody was told that the file is written.
            if (planned) refused = ModelLods.Refusal(model, context.RootMeshGetsNode);
            if (refused != null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, $"no LODs yet, and none can be made: {refused}");
                return false;
            }
            if (planned)
                report.Add(PrepareLevel.Changed, Subject(model), Check,
                    $"no LODs yet: {MeshValidation.Plural(count, "LOD is", "LODs are")} made as LOD Gen does and written into the FBX");
            return true;
        }

        IEnumerator<float> Run(PrepareContext context, PrepareReport report, bool sliced)
        {
            string model = context.Target.ModelPath;
            if (!Needed(context, report, false)) yield break;
            // What the steps before changed in the importer is imported first: the levels are made of the model as it is then.
            context.ImportPending();
            // Renaming the source nodes rebinds and reopens a scene that uses them: the scene object is found again after.
            context.Target.Remember();
            var maker = make ?? ModelLods.Make;
            ModelLods made = null;
            void Stopped()
            {
                Renamed(model, made, report);
                report.Add(PrepareLevel.Warning, Subject(model), Check,
                    $"the making stopped before its end (Cancel, or an error in the Console); unless the Console says the FBX was written, {Otherwise(made)}");
            }
            using (var steps = PrepareMaking.Steps(() => maker(model, ModelLods.Options(count), sliced, result => made = result), sliced, Stopped))
                while (steps.MoveNext()) yield return steps.Current;
            Report(model, made, report);
        }

        static void Report(string model, ModelLods made, PrepareReport report)
        {
            if (made == null)
            {
                report.Add(PrepareLevel.Warning, Subject(model), Check, "no LODs were made (see the Console); the model is as it was");
                return;
            }
            // Also when no level was written: the file, and what uses the model, hold the new names then.
            Renamed(model, made, report);
            var lines = made.levels.Select(Line).ToList();
            int levels = made.levels.Select(level => level.lodLevel).Distinct().Count();
            if (made.written)
                report.Add(PrepareLevel.Changed, Subject(model), Check,
                    $"{MeshValidation.Plural(levels, "LOD", "LODs")} made as LOD Gen does and written into the FBX", lines);
            else
                report.Add(PrepareLevel.Warning, Subject(model), Check, $"no LODs were written: {made.refusal ?? "see the Console"}; {Otherwise(made)}", lines);
            if (made.written && made.ungrouped)
                report.Add(PrepareLevel.Warning, Subject(model), Check,
                    "the FBX holds the LODs, but LOD0's node has not taken its _LOD0 name yet (see the Console: an open scene that uses the model "
                    + "has unsaved changes), so the import makes no LOD Group and every LOD shows at once. Save the scene, then save the model from LOD Gen");
            foreach (var level in made.levels.Where(level => level.targetNotReached && !string.IsNullOrEmpty(level.reductionNote)))
                report.Add(PrepareLevel.Warning, $"'{level.meshName}'", Check, level.reductionNote);
        }

        // What stands in the model when no level was written: made is null while nothing was done yet.
        static string Otherwise(ModelLods made)
            => made == null || made.renamed.Count == 0 ? "the model is as it was" : $"only its source nodes were renamed ({string.Join(", ", made.renamed)})";

        // A change of its own, whatever became of the levels: the file was written and the scenes and prefabs that use it follow.
        static void Renamed(string model, ModelLods made, PrepareReport report)
        {
            if (made == null || made.renamed.Count == 0) return;
            report.Add(PrepareLevel.Changed, Subject(model), NamesCheck,
                $"the source {(made.renamed.Count == 1 ? "node" : "nodes")} took the LOD0 name the levels are grouped by: {string.Join(", ", made.renamed)}");
        }

        // "SM_Bench_LOD1: 1 200 → 380 triangles (32%)".
        static string Line(LodPipelineOps.LodInfo level)
        {
            int source = level.actualRatio > 0 ? Mathf.RoundToInt(level.simplifiedTris / level.actualRatio) : level.simplifiedTris;
            return $"{level.meshName}: {source} → {MeshValidation.Plural(level.simplifiedTris, "triangle", "triangles")} ({UiNumber.Of(100.0 * level.actualRatio, "0")}%)";
        }

        static string Subject(string model) => $"'{model}'";
    }
}
