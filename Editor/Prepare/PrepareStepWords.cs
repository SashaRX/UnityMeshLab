// PrepareStepWords.cs — what each step of the chain comes to for a selection, in the few words that fit one line of the
// Prepare tab: "makes a Static prefab beside the FBX" for a model, "sets the name and Static, makes no prefab" for an
// object in a scene. Static is said wherever the recipe sets it: a door or a prop that moves must not have it, and nothing
// else in the tab tells before the run. What the step is for in full is its own Purpose, the line's tooltip. Pure data in and out.

using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class PrepareStepWords
    {
        /// <summary>What <paramref name="step"/> does to targets of these kinds; with none, what it is for on a model.</summary>
        internal static string Does(IPrepareStep step, IReadOnlyCollection<PrepareTargetKind> kinds)
        {
            bool scene = Only(kinds, PrepareTargetKind.SceneObject), prefab = Only(kinds, PrepareTargetKind.PrefabAsset);
            switch (step.Name)
            {
                case ValidateStep.StepName: return "checks, changes nothing";
                case FixStep.StepName: return "repairs and cleans the FBX file";
                case PresetStep.StepName:
                    // Said of a recipe that takes something: with nothing selected there is no recipe to speak of.
                    return kinds.Count > 0 && step is PresetStep preset && !preset.HasPreset ? PresetStep.NoPreset : "sets the FBX's import settings";
                case MaterialStep.StepName: return "connects the project's materials";
                case LodStep.StepName: return "adds LODs where there are none";
                case Uv2Step.StepName: return "makes a lightmap UV where none was made";
                case CollisionStep.StepName: return "adds collision where there is none";
                case ColliderStep.StepName: return scene ? "puts colliders on the object" : "puts colliders on the prefab";
                case PrefabStep.StepName:
                    bool still = step is PrefabStep made && made.MakesStatic;
                    if (scene) return still ? "sets the name and Static, makes no prefab" : "sets the name, makes no prefab";
                    if (prefab) return still ? "sets Static on the prefab" : "changes the prefab in place";
                    if (kinds.Count > 0 && !Only(kinds, PrepareTargetKind.ModelAsset)) return still ? "makes or changes the prefab, Static" : "makes or changes the prefab";
                    return still ? "makes a Static prefab beside the FBX" : "makes a prefab beside the FBX";
                default: return "";
            }
        }

        static bool Only(IReadOnlyCollection<PrepareTargetKind> kinds, PrepareTargetKind kind) => kinds.Count > 0 && kinds.All(k => k == kind);
    }
}
