// PrepareStepWords.cs — what each step of the chain comes to for a selection, in the few words that fit one line of the
// Prepare tab: "makes a prefab beside the FBX" for a model, "sets the name and Static, makes no prefab" for an object in
// a scene. What the step is for in full is its own Purpose, the line's tooltip. Pure data in and out.

using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class PrepareStepWords
    {
        /// <summary>What <paramref name="step"/> does to targets of these kinds; with none, as for a model.</summary>
        internal static string Does(IPrepareStep step, IReadOnlyCollection<PrepareTargetKind> kinds)
        {
            bool scene = Only(kinds, PrepareTargetKind.SceneObject), prefab = Only(kinds, PrepareTargetKind.PrefabAsset);
            switch (step.Name)
            {
                case ValidateStep.StepName: return "checks, changes nothing";
                case FixStep.StepName: return "repairs and cleans the FBX file";
                case PresetStep.StepName:
                    return step is PresetStep preset && !preset.HasPreset ? "no preset chosen in the recipe" : "sets the FBX's import settings";
                case MaterialStep.StepName: return "connects the project's materials";
                case LodStep.StepName: return "adds LODs to an FBX without";
                case Uv2Step.StepName: return "makes a lightmap UV where none was made";
                case CollisionStep.StepName: return "adds collision to an FBX without";
                case ColliderStep.StepName: return scene ? "puts colliders on the object" : "puts colliders on the prefab";
                case PrefabStep.StepName:
                    if (scene) return "sets the name and Static, makes no prefab";
                    if (prefab) return "sets Static on the prefab";
                    return kinds.Count == 0 || Only(kinds, PrepareTargetKind.ModelAsset) ? "makes a prefab beside the FBX" : "makes or changes the prefab";
                default: return "";
            }
        }

        static bool Only(IReadOnlyCollection<PrepareTargetKind> kinds, PrepareTargetKind kind) => kinds.Count > 0 && kinds.All(k => k == kind);
    }
}
