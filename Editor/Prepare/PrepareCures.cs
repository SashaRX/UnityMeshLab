// PrepareCures.cs — which of Validate's errors a step of the run may cure. Apply waits with such an
// error until the step has changed the model and it was checked again; every other error stops Apply
// before a file is touched, since nothing the run does would take it away (a scaled node, a file
// in centimetres that Fix does not convert, a LOD with too many triangles).
//
// Fix says exactly what it fixes: its plan names the check and the mesh (or the file whose units it converts), or the object its Scene Cleanup
// takes out of the file, which takes that object's own errors with it. Preset and UV2 say no more than
// that they change the model's import, so for them it is a list of checks an import setting or a lightmap
// UV made anew can satisfy. LOD, Collision and Materials act only where there is nothing yet and cure none.
// Pure data in and out.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class PrepareCures
    {
        // What the importer sets or makes: the scale, the channels it can calculate or generate, and the faces
        // and vertices whose size, weld or normals follow from its settings. Not what stands in the file.
        static readonly HashSet<string> ByPreset = new HashSet<string>(StringComparer.Ordinal)
        {
            ModelRequirements.ImportScaleCheck, ModelRequirements.SizeCheck, ModelRequirements.ChannelsCheck,
            ModelRequirements.NoLightmapUvCheck, ModelRequirements.LightmapUvCheck, ModelRequirements.FiniteValuesCheck,
            ModelRequirements.DegenerateFacesCheck, ModelRequirements.TinyFacesCheck, ModelRequirements.ShortEdgesCheck,
            ModelRequirements.UnusedVerticesCheck, ModelRequirements.FlippedNormalsCheck, ModelRequirements.VertexLimitCheck,
        };

        static readonly HashSet<string> ByUv2 = new HashSet<string>(StringComparer.Ordinal)
        {
            ModelRequirements.NoLightmapUvCheck, ModelRequirements.LightmapUvCheck,
        };

        static readonly HashSet<string> Cleanups = new HashSet<string>(StringComparer.Ordinal)
        {
            FbxSceneCleanup.CamerasCheck, FbxSceneCleanup.HiddenCheck, FbxSceneCleanup.DummiesCheck,
        };

        /// <summary>Whether each error of <paramref name="check"/> may be cured by one of <paramref name="changing"/>, the steps that change the model.</summary>
        internal static bool All(PrepareReport check, IReadOnlyList<PrepareStepResult> changing)
            => check.Lines.Where(l => l.level == PrepareLevel.Error).All(error => changing.Any(step => May(step, error)));

        /// <summary>Whether the changes <paramref name="step"/> plans may take <paramref name="error"/> away.</summary>
        internal static bool May(PrepareStepResult step, PrepareLine error)
        {
            var changes = step.Report.Lines.Where(l => l.level == PrepareLevel.Changed).ToList();
            if (changes.Count == 0) return false;
            switch (step.Step.Name)
            {
                case FixStep.StepName: return changes.Any(c => Fixes(c, error)) || TakesOut(changes, error);
                case PresetStep.StepName: return ByPreset.Contains(error.check);
                case Uv2Step.StepName: return ByUv2.Contains(error.check);
                default: return false;
            }
        }

        /// <summary>Whether a planned change is the fix of an error: the same check on the same mesh, or on the same file.</summary>
        internal static bool Fixes(PrepareLine change, PrepareLine error)
        {
            if (change.check != error.check) return false;
            if (Bare(change.subject) == Bare(error.subject)) return true;
            string mesh = SubjectMesh(change.subject);
            return mesh != null && mesh == SubjectMesh(error.subject);
        }

        // A file's path stands in a subject with quotes or without.
        static string Bare(string subject) => (subject ?? "").Trim('\'');

        // An error about an object the Scene Cleanup takes out goes with it: a mesh on or under such an object, or
        // a finding that names only such objects (the scaled nodes of a Node scale line).
        static bool TakesOut(List<PrepareLine> changes, PrepareLine error)
        {
            var gone = new HashSet<string>(changes.Where(c => Cleanups.Contains(c.check))
                .Select(c => PrepareHelp.SubjectPath(c.subject)).Where(n => n != null), StringComparer.Ordinal);
            if (gone.Count == 0) return false;
            string subject = PrepareHelp.SubjectPath(error.subject);
            if (subject != null && subject.Split('/').Any(gone.Contains)) return true;
            // A line that names the first few and counts the rest may hold one that stays.
            var named = Quoted(error.message);
            return error.check == ModelRequirements.NodeScaleCheck && named.Count > 0 && named.All(gone.Contains)
                && !error.message.Contains(ModelFileChecks.More);
        }

        // The mesh a subject is about: the one it names ('Other/Seat' (mesh 'Back') → Back), else
        // the one named as its node ('Other/Seat' → Seat); null without a quoted name.
        static string SubjectMesh(string subject)
        {
            var parts = (subject ?? "").Split('\'');
            if (parts.Length > 3) return parts[3];
            return parts.Length > 1 ? parts[1].Substring(parts[1].LastIndexOf('/') + 1) : null;
        }

        static List<string> Quoted(string text)
            => (text ?? "").Split('\'').Where((_, i) => i % 2 == 1).ToList();
    }
}
