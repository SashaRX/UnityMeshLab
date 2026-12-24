// PrepareWrites.cs — which files an Apply writes, worked out from its plan: the FBX (Fix, LOD, Collision), the
// import settings beside it (Preset, Materials, UV2), its sidecar (UV2; with LOD and Collision what is kept of them) and
// the prefab (Colliders, Prefab). None of these has Undo, so the Prepare tab says the counts beside its buttons, and it
// and the Apply menu item ask once (Agreed), with the FBX files in a list, before the first of them is replaced. A scene
// object is the one thing a run changes with Undo.
//
// A plan is made of the model as it is: what the steps after a change of the model find new in it (a collider for the
// collision just made) stands in no plan. The prefabs and objects those steps may change so are told apart (following).
//
// Reads a target's model path (an asset look-up): made once a run is over, never while drawing.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PrepareWrites
    {
        /// <summary>The FBX files replaced, each with the names of the steps that write it.</summary>
        internal readonly SortedDictionary<string, List<string>> fbx = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        /// <summary>The models whose import settings (.meta) change.</summary>
        internal readonly SortedSet<string> settings = new SortedSet<string>(StringComparer.Ordinal);
        /// <summary>The models that get a lightmap UV.</summary>
        internal readonly SortedSet<string> lightmapUvs = new SortedSet<string>(StringComparer.Ordinal);
        /// <summary>The sidecars written: with the lightmap UV, or with what is kept of the levels and the collision made.</summary>
        internal readonly SortedSet<string> sidecars = new SortedSet<string>(StringComparer.Ordinal);
        internal readonly SortedSet<string> prefabs = new SortedSet<string>(StringComparer.Ordinal);
        /// <summary>The scene objects changed, with Undo: the objects themselves, since two may have one path.</summary>
        internal readonly HashSet<PrepareTarget> objects = new HashSet<PrepareTarget>();
        /// <summary>The targets no step plans a change of yet, whose steps come after a change of their model: they may find something to do then.</summary>
        internal readonly HashSet<PrepareTarget> following = new HashSet<PrepareTarget>();

        /// <summary>How many targets errors stop before anything is written.</summary>
        internal int stopped;

        internal bool Any => Files || objects.Count > 0;

        /// <summary>Whether a file is written: what Undo does not take back.</summary>
        internal bool Files => fbx.Count + settings.Count + lightmapUvs.Count + prefabs.Count > 0;

        /// <summary>What an Apply writes that comes out as these plans say; a target its errors stop writes nothing.</summary>
        internal static PrepareWrites Of(IEnumerable<PrepareResult> plans)
        {
            var writes = new PrepareWrites();
            foreach (var plan in plans ?? Enumerable.Empty<PrepareResult>())
            {
                if (plan.BlocksApply) writes.stopped++;
                if (plan.BlocksApply || !plan.Changes) continue;
                string model = plan.Target.ModelPath;
                foreach (var step in plan.Steps.Where(s => s.Changes)) writes.Add(plan.Target, model, step.Step);
                bool HierarchyStep(PrepareStepResult s) => !(s.Step is IImporterStep) && !(s.Step is ICheckStep) && s.Skipped == null;
                if (model != null && !plan.Steps.Any(s => HierarchyStep(s) && s.Changes) && plan.Steps.Any(HierarchyStep)
                    && plan.Steps.Any(s => s.Changes && s.Step is IImporterStep)) writes.following.Add(plan.Target);
            }
            return writes;
        }

        /// <summary>The prefab a run over the target changes: a model's own beside it, or the target itself; null for a scene object.</summary>
        internal static string PrefabOf(PrepareTarget target)
            => target.Kind == PrepareTargetKind.SceneObject ? null
                : target.Kind == PrepareTargetKind.ModelAsset ? PrefabStep.VariantPath(target.AssetPath) : target.AssetPath;

        void Add(PrepareTarget target, string model, IPrepareStep step)
        {
            if (!(step is IImporterStep))
            {
                if (PrefabOf(target) is string prefab) prefabs.Add(prefab);
                else objects.Add(target);
                return;
            }
            if (model == null) return;
            switch (Part(step.Name))
            {
                case ModelPart.File:
                    if (!fbx.TryGetValue(model, out var steps)) fbx[model] = steps = new List<string>();
                    if (!steps.Contains(step.Name)) steps.Add(step.Name);
                    // The save that writes levels or collision into the FBX keeps what it made of them beside it.
                    if (step.Name != FixStep.StepName && (ModelUv2.Kept || SidecarStore.Exists(model))) sidecars.Add(SidecarStore.PathFor(model));
                    break;
                case ModelPart.LightmapUv:
                    // The import settings the UV needs are set with it, also where no sidecar keeps it.
                    lightmapUvs.Add(model);
                    settings.Add(model);
                    if (ModelUv2.Kept) sidecars.Add(SidecarStore.PathFor(model));
                    break;
                default: settings.Add(model); break;
            }
        }

        enum ModelPart { File, Settings, LightmapUv }

        static ModelPart Part(string step)
        {
            switch (step)
            {
                case FixStep.StepName: case LodStep.StepName: case CollisionStep.StepName: return ModelPart.File;
                case Uv2Step.StepName: return ModelPart.LightmapUv;
                default: return ModelPart.Settings;
            }
        }

        /// <summary>
        /// What the steps of <paramref name="results"/> changed in the model itself, as the start of a sentence ("the model's
        /// FBX and import settings were changed"); null when nothing was.
        /// </summary>
        internal static string ModelParts(IEnumerable<PrepareStepResult> results)
        {
            var parts = results.Where(r => r.Step is IImporterStep && r.Changes && r.Made).Select(r => Part(r.Step.Name)).Distinct().OrderBy(p => p).ToList();
            if (parts.Count == 0) return null;
            bool several = parts.Count > 1 || parts[0] == ModelPart.Settings;
            return $"the model's {Joined(parts.Select(Named).ToList())} {(several ? "were" : "was")} changed";
        }

        static string Named(ModelPart part)
        {
            switch (part)
            {
                case ModelPart.File: return "FBX";
                case ModelPart.LightmapUv: return "lightmap UV";
                default: return "import settings";
            }
        }

        /// <summary>What an Apply changes in one of the FBX files, in a few words, for its row in the question before the write.</summary>
        internal string FbxChanges(string path) => string.Join(", ", fbx[path].Select(step =>
        {
            switch (step)
            {
                case FixStep.StepName: return "repaired and cleaned up";
                case LodStep.StepName: return "LODs added";
                case CollisionStep.StepName: return "collision added";
                default: return step;
            }
        }));

        /// <summary>
        /// Asks once for every FBX file these plans replace, and gives the targets of <paramref name="targets"/> an Apply may
        /// go on with: all of them when no FBX is replaced, those whose file was agreed to, none when the user cancelled.
        /// </summary>
        internal List<(PrepareTarget target, PrepareChain chain)> Agreed(IReadOnlyList<(PrepareTarget target, PrepareChain chain)> targets)
        {
            if (fbx.Count == 0) return targets.ToList();
            string beside = BesideTheFbx();
            var picked = FbxOverwritePrompt.Ask("Apply: Overwrite FBX", "the changes in the list" + (beside == null ? "" : $"; beside the files, {beside}") + ". There is no Undo",
                fbx.Keys.Select(path => (path, -1, FbxChanges(path))));
            if (picked.Count == 0) return new List<(PrepareTarget target, PrepareChain chain)>();
            return targets.Where(t => !(t.target.ModelPath is string model) || !fbx.ContainsKey(model) || picked.Contains(model)).ToList();
        }

        /// <summary>The counts in a sentence for the tab: "Writes 3 FBX files and 3 prefabs. No Undo."</summary>
        internal string Words()
        {
            if (!Any) return stopped > 0 ? "Apply would write nothing: errors stop it." : "Nothing to write: everything is as the recipe wants it.";
            var files = FileCounts();
            string scene = objects.Count == 0 ? "" : $"{MeshValidation.Plural(objects.Count, "object", "objects")} in the scene";
            if (files.Count == 0) return $"Changes {scene}; Undo takes it back.";
            return objects.Count == 0
                ? $"Writes {Joined(files)}. No Undo."
                : $"Writes {Joined(files)}: no Undo. Changes {scene}: only that has Undo.";
        }

        /// <summary>What is written beside the FBX files, for the question before them ("3 prefabs and the import settings of 2 models"); null for nothing.</summary>
        internal string BesideTheFbx()
        {
            var files = FileCounts(withFbx: false);
            return files.Count == 0 ? null : Joined(files);
        }

        List<string> FileCounts(bool withFbx = true)
        {
            var parts = new List<string>();
            if (withFbx && fbx.Count > 0) parts.Add(MeshValidation.Plural(fbx.Count, "FBX file", "FBX files"));
            if (lightmapUvs.Count > 0) parts.Add(MeshValidation.Plural(lightmapUvs.Count, "lightmap UV", "lightmap UVs"));
            if (prefabs.Count > 0) parts.Add(MeshValidation.Plural(prefabs.Count, "prefab", "prefabs"));
            // Last: whatever stood after "of 1 model" would read as that model's too.
            if (settings.Count > 0) parts.Add($"the import settings of {MeshValidation.Plural(settings.Count, "model", "models")}");
            return parts;
        }

        static string Joined(IReadOnlyList<string> parts)
            => parts.Count < 2 ? string.Concat(parts) : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[parts.Count - 1]}";
    }
}
