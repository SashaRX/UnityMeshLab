// FixStep.cs — the Fix step, after Validate: the simple errors a model fails Validate on are
// fixed in the model's own file, so the model is checked again fixed (Validate's errors wait for
// the reimport, as for Preset and Materials). Preview lists each fix as a change; Apply writes
// them into the FBX in one save (FbxExport.WriteRepairs) and reimports it. A fix is one the file
// can take without a decision: an error past its limit is left for Validate to report.
//
// The fixes:
// - a file in centimetres (or another unit) is converted to metres (FbxUnits), when the recipe says so: the
//   lengths in the file, not the size in Unity. Two trial imports, of the file as it is and converted, are compared
//   before it is replaced, and the file is left alone when anything of the model would look or stand otherwise. It
//   is made first, so the others go into the converted file;
// - a lightmap UV (UV1) a little outside [0,1] is clamped onto the unit square's edge, up to the
//   recipe's limit; farther out the faces would be squashed there, and it needs a repack. Only
//   the changed corners of that channel are written;
// - a collision mesh's faces without area (MeshValidation's degenerate faces: no area for
//   their size, a height at most a millionth of their longest edge) are removed: a
//   collider needs no face that covers nothing, and the mesh holds positions and faces alone,
//   so it is written whole. A render mesh's are left for Cleanup or the DCC: written whole it
//   would lose its polygons (quads) and the channels a triangle list does not carry;
// - the recipe's Scene Cleanup (FbxSceneCleanup): cameras and lights, hidden objects, empty
//   dummies, animation takes and the media embedded in the file taken out, an object a scene
//   or prefab uses left with the reason. It is written before them, on the file's own records, and
//   the mesh fixes then go into the cleaned file (a mesh it took out takes no fix: a Preview
//   leaves out the fixes of the meshes the cleanup would take out, as Apply finds them gone).
//
// It changes the model's file, whichever target the run prepares: a model asset, or a scene
// object made from one (every object made from the model gets the fix; the file's change has
// no Undo). A prefab asset is skipped: its contents are open while the model would reimport.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>The fixes the Fix step makes.</summary>
    [Flags]
    internal enum ModelFixes
    {
        None = 0,
        /// <summary>A lightmap UV a little outside [0,1] is clamped into it.</summary>
        LightmapUv = 1,
        /// <summary>A collision mesh's faces without area are removed.</summary>
        CollisionFaces = 2,
        All = LightmapUv | CollisionFaces,
    }

    internal sealed class FixStep : ISlicedImporterStep
    {
        internal const string StepName = "Fix";
        const string Check = ModelRequirements.LightmapUvCheck;
        // Validate's name for the finding: the runner pairs a fix with the error it cures by it.
        const string FacesCheck = ModelRequirements.DegenerateFacesCheck;

        /// <summary>How far outside [0,1] a lightmap UV is clamped by default, in UV units.</summary>
        internal const float DefaultMaxClamp = .02f;

        readonly float maxClamp;
        readonly ModelFixes fixes;
        readonly Func<string, IReadOnlyList<MeshEntry>, IReadOnlyList<Mesh>, FbxWriteOutcome> write;
        readonly FbxSceneFaults scene;
        readonly bool metres;

        /// <param name="maxClamp">The farthest outside [0,1] a lightmap UV is clamped from; farther is left as it is.</param>
        /// <param name="fixes">The fixes it makes; every one by default.</param>
        /// <param name="write">Writes the entries' UV1 and the meshes' geometry (each the FBX mesh of its name) into the FBX at a path; FbxExport.WriteRepairs when null.</param>
        /// <param name="scene">What the scene cleanup takes out of the file (<see cref="FbxSceneCleanup"/>); nothing by default.</param>
        /// <param name="metres">A file in another unit is converted to metres (<see cref="FbxUnits"/>); not by default.</param>
        internal FixStep(float maxClamp = DefaultMaxClamp, ModelFixes fixes = ModelFixes.All,
            Func<string, IReadOnlyList<MeshEntry>, IReadOnlyList<Mesh>, FbxWriteOutcome> write = null,
            FbxSceneFaults scene = FbxSceneFaults.None, bool metres = false)
        {
            this.maxClamp = Mathf.Max(0f, maxClamp);
            this.fixes = fixes;
            this.write = write;
            this.scene = scene;
            this.metres = metres;
        }

        public string Name => StepName;

        /// <summary>What the scene cleanup takes out of the model's file.</summary>
        internal FbxSceneFaults Scene => scene;

        /// <summary>Whether a file in another unit is converted to metres.</summary>
        internal bool Metres => metres;

        public string Purpose => "Fixes simple errors in the FBX file itself: a lightmap UV a little outside [0,1] is moved onto the edge, "
            + "and faces without area are removed from collision meshes. A file in centimetres is converted to metres, the model in Unity staying as it is. It also takes out of the file what the recipe's Scene Cleanup names "
            + "(cameras and lights, empty objects…), but nothing a scene or prefab uses.";

        public string SkipReason(PrepareContext context)
        {
            string model = context.Target.ModelPath;
            if (model == null) return "it is not made from a model: there is no file to fix";
            if (!model.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return "only an FBX file can be fixed";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return null;
#else
            return "the FBX Exporter package is not installed: the file cannot be written";
#endif
        }

        public void Plan(PrepareContext context, PrepareReport report) => Run(context, report, false);

        public void Apply(PrepareContext context, PrepareReport report) => Run(context, report, true);

        /// <summary>
        /// <see cref="Apply"/> in the steps of a job's sliced stage: a mesh read a step, then the FBX write in its steps
        /// (<see cref="FbxExport.WriteRepairsSteps"/>: the file loaded on a worker, the save and its import the last step).
        /// Stopped before the end (Cancel), the file is as it was and the report says nothing was written.
        /// </summary>
        public IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report) => RunSteps(context, report, true, true);

        void Run(PrepareContext context, PrepareReport report, bool apply)
        {
            UiJob.RunToEnd(RunSteps(context, report, apply, false));
        }

        /// <summary>
        /// The lightmap UVs outside [0,1] past rounding, and the farthest any lies outside
        /// (<see cref="MeshValidation.LightmapTolerance"/>, the bound Validate reports from).
        /// </summary>
        internal static (int outside, float overshoot) Outside(IReadOnlyList<Vector2> uv)
        {
            int outside = 0;
            float overshoot = 0f;
            foreach (var value in uv)
            {
                float distance = XatlasRepack.UnitOvershoot(value);
                if (distance <= MeshValidation.LightmapTolerance) continue;
                ++outside;
                overshoot = Mathf.Max(overshoot, distance);
            }
            return (outside, overshoot);
        }

        IEnumerator<float> RunSteps(PrepareContext context, PrepareReport report, bool apply, bool sliced)
        {
            string model = context.Target.ModelPath;
            var copies = new List<Mesh>();
            var entries = new List<MeshEntry>();
            var reshaped = new List<Mesh>();
            var changes = new List<(string subject, string check, string message, string mesh)>();
            FbxScenePlan cleanup = null;
            bool over = false, cleaned = false, converted = false;
            string Above(string one, string several) => cleaned && converted ? $"the changes above {several}" : $"the {(cleaned ? "scene cleanup" : "conversion")} above {one}";
            try
            {
                if (metres && AssetImporter.GetAtPath(model) is ModelImporter importer && FbxUnits.Differ(importer))
                {
                    using var units = Convert(importer, sliced, apply, () => converted = true, report);
                    while (units.MoveNext()) yield return 0.3f * units.Current;
                }
                if (scene != FbxSceneFaults.None)
                {
                    using var read = PlanScene(model, sliced, apply, p => cleanup = p, report);
                    while (read.MoveNext()) yield return read.Current;
                }

                // Validate's rule: a mesh no node renders, used by a collision node or a MeshCollider.
                var collisionOnly = ModelValidation.CollisionOnlyMeshes(AssetDatabase.LoadAssetAtPath<GameObject>(model));
                var meshes = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().OrderBy(m => m.name, StringComparer.Ordinal).ToList();
                for (int m = 0; m < meshes.Count; m++)
                {
                    var mesh = meshes[m];
                    if (sliced && m > 0)
                    {
                        yield return 0.3f * m / meshes.Count;
                        if (mesh == null) continue;
                    }
                    bool collision = collisionOnly.Contains(mesh) || MeshNaming.IsCollision(mesh.name);
                    if (collision ? (fixes & ModelFixes.CollisionFaces) == 0
                        : (fixes & ModelFixes.LightmapUv) == 0 || !mesh.HasVertexAttribute(VertexAttribute.TexCoord1)) continue;
                    var working = MeshAccess.ReadableCopy(mesh);
                    working.name = mesh.name;
                    working.hideFlags = HideFlags.HideAndDontSave;
                    copies.Add(working);
                    if (collision) PlanFaces(model, working, reshaped, changes, report);
                    else PlanClamp(model, mesh, working, entries, changes, report);
                }
                bool sceneChanges = cleanup?.Changes == true;
                if (changes.Count == 0 && !sceneChanges)
                {
                    if (report.Lines.Count == 0) report.Add(PrepareLevel.Unchanged, $"'{model}'", "Fix", "nothing to fix");
                    over = true;
                    yield break;
                }
                if (sceneChanges && apply)
                {
                    var written = FbxWriteOutcome.NotWritten;
                    string failure = null;
                    using (var steps = WriteScene(model, cleanup, o => written = o, e => failure = e, sliced))
                        while (steps.MoveNext()) yield return 0.3f * steps.Current;
                    if (written == FbxWriteOutcome.Written)
                    {
                        cleaned = true;
                        foreach (var (subject, check, message) in cleanup.removed) report.Add(PrepareLevel.Changed, subject, check, message);
                        // A mesh the cleanup took out is gone with its object: its fix has nothing to go into.
                        var left = new HashSet<string>(AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().Select(m => m.name), StringComparer.Ordinal);
                        entries.RemoveAll(e => e.fbxMesh == null || !left.Contains(e.fbxMesh.name));
                        reshaped.RemoveAll(m => !left.Contains(m.name));
                        changes.RemoveAll(c => !left.Contains(c.mesh));
                    }
                    else report.Add(PrepareLevel.Warning, $"'{model}'", "Scene cleanup", $"the FBX's scene was not cleaned{(failure != null ? ": " + failure : "")}; the file is as it was");
                    if (changes.Count == 0)
                    {
                        over = true;
                        yield break;
                    }
                }
                else if (sceneChanges)
                {
                    foreach (var (subject, check, message) in cleanup.removed) report.Add(PrepareLevel.Changed, subject, check, message);
                    // As Apply finds after the cleanup's write: a mesh it takes out with its object takes no fix.
                    var gone = FbxSceneCleanup.MeshesTakenOut(model, cleanup);
                    entries.RemoveAll(e => e.fbxMesh != null && gone.Contains(e.fbxMesh.name));
                    reshaped.RemoveAll(m => gone.Contains(m.name));
                    changes.RemoveAll(c => gone.Contains(c.mesh));
                }
                var outcome = FbxWriteOutcome.Written;
                if (apply && write != null) outcome = write(model, entries, reshaped);
                else if (apply)
                {
                    bool written = false;
                    using var steps = FbxExport.WriteRepairsSteps(model, entries, reshaped, o => { outcome = o; written = true; }, sliced);
                    while (steps.MoveNext()) yield return 0.3f + 0.7f * steps.Current;
                    if (!written) outcome = FbxWriteOutcome.NotWritten;
                }
                over = true;
                if (outcome == FbxWriteOutcome.NotWritten)
                {
                    report.Add(PrepareLevel.Warning, $"'{model}'", "Fix", cleaned || converted
                        ? $"the mesh fixes were not written (see the Console); {Above("is", "are")} in the FBX"
                        : "the FBX was not written (see the Console); the model is as it was");
                    yield break;
                }
                if (outcome == FbxWriteOutcome.Unchanged)
                {
                    report.Add(PrepareLevel.Unchanged, $"'{model}'", "Fix", cleaned || converted
                        ? $"the FBX already holds the mesh fixes; only {Above("was", "were")} written"
                        : "the FBX already holds the fixes; it is left as it is");
                    yield break;
                }
                // The file is changed either way: the fixes are in it.
                foreach (var (subject, check, message, _) in changes) report.Add(PrepareLevel.Changed, subject, check, message);
                if (outcome == FbxWriteOutcome.WrittenUnconfigured)
                    report.Add(PrepareLevel.Warning, $"'{model}'", "Fix",
                        "the FBX was written, but an import setting it needs could not be set (see the Console; a read-only .meta, say): the import may not show the fix until it is");
            }
            finally
            {
                if (!over) report.Add(PrepareLevel.Warning, $"'{model}'", "Fix", cleaned || converted
                    ? $"the fix stopped before its end (Cancel, or an error in the Console): {Above("is", "are")} in the FBX, the other fixes are not unless the Console says so"
                    : "the fix stopped before its end (Cancel, or an error in the Console); unless the Console says the FBX was written, the model is as it was");
                foreach (var copy in copies) if (copy != null) Object.DestroyImmediate(copy);
            }
        }

        void PlanClamp(string model, Mesh mesh, Mesh working, List<MeshEntry> entries,
            List<(string subject, string check, string message, string mesh)> changes, PrepareReport report)
        {
            var uv = new List<Vector2>();
            working.GetUVs(1, uv);
            var (outside, overshoot) = Outside(uv);
            if (outside == 0) return;
            string count = MeshValidation.Plural(outside, "vertex of the lightmap UV", "vertices of the lightmap UV");
            if (overshoot > maxClamp)
            {
                report.Add(PrepareLevel.Unchanged, $"'{mesh.name}'", Check,
                    $"{count} up to {F(overshoot)} outside [0,1]: too far for a clamp (at most {F(maxClamp)}), which would squash their faces on the edge; make the layout again with Make Lightmap UVs in UV2 Transfer");
                return;
            }
            var clamped = uv.ToArray();
            XatlasRepack.ClampUvsToUnit(clamped, out _);
            working.SetUVs(1, clamped);
            entries.Add(new MeshEntry { fbxMesh = mesh, originalMesh = working });
            changes.Add(($"'{mesh.name}'", Check, $"{count} clamped into [0,1] (up to {F(overshoot)} outside), in '{model}'", mesh.name));
        }

        // The working copy loses its degenerate faces (MeshHygieneUtility: a triangle dropped, a
        // quad dropped or split along its other diagonal). A collision mesh left without a face
        // is not written: nothing would collide.
        static void PlanFaces(string model, Mesh working, List<Mesh> reshaped,
            List<(string subject, string check, string message, string mesh)> changes, PrepareReport report)
        {
            int removed = MeshHygieneUtility.RemoveDegenerateFaces(working, out int stuck);
            if (stuck > 0)
                report.Add(PrepareLevel.Unchanged, $"'{working.name}'", FacesCheck,
                    $"{MeshValidation.Plural(stuck, "quad", "quads")} with a doubled corner cannot be fixed as a quad; fix {(stuck == 1 ? "it" : "them")} in the 3D program");
            if (removed == 0) return;
            string count = MeshValidation.Plural(removed, "face", "faces");
            long indices = 0;
            for (int s = 0; s < working.subMeshCount; ++s) indices += (long)working.GetIndexCount(s);
            if (indices == 0)
            {
                report.Add(PrepareLevel.Unchanged, $"'{working.name}'", FacesCheck, $"{count} without area, and no other: the collision mesh would be left empty; fix it in the 3D program");
                return;
            }
            reshaped.Add(working);
            changes.Add(($"'{working.name}'", FacesCheck, $"{count} without area removed from the collision mesh, in '{model}'", working.name));
        }

        // The file's records read, on a worker inside a job's sliced step: its scene (null: an ASCII file), or why it could not be.
        static IEnumerator<float> ReadFile(string model, bool sliced, Action<(FbxSceneGraph graph, string error)> take)
        {
            string full = AssetFilePath.Physical(model);
            (FbxSceneGraph, string) Read()
            {
                // Kept per version of the file: a run's Prefetch read it on a worker, so a Preview finds it read.
                try { return (ModelFileReads.Scene(full), null); }
                catch (Exception ex) when (IsOfTheFile(ex)) { return (null, ex.Message); }
            }
            if (sliced)
            {
                using var wait = UiJob.Wait("Reading the FBX scene", _ => Read(), take, 0.05f);
                while (wait.MoveNext()) yield return wait.Current;
            }
            else take(Read());
        }

        static bool IsOfTheFile(Exception ex) => ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException;

        // The file in metres: a plan's line, or the conversion made (`done` is called once it is written). What cannot be
        // converted, or would not import as it does now, stays as it is, with the reason.
        static IEnumerator<float> Convert(ModelImporter importer, bool sliced, bool apply, Action done, PrepareReport report)
        {
            string model = importer.assetPath, subject = $"'{model}'", unit = ModelFileChecks.UnitName(importer.fileScale);
            (FbxSceneGraph graph, string error) read = (null, null);
            using (var reading = ReadFile(model, sliced, r => read = r))
                while (reading.MoveNext()) yield return reading.Current;
            string refusal = read.error != null ? $"it could not be read ({read.error})" : FbxUnits.Refusal(importer, read.graph);
            if (refusal != null)
            {
                report.Add(PrepareLevel.Unchanged, subject, ModelRequirements.UnitsCheck, $"the file stays in {unit}: {refusal}");
                yield break;
            }
            string message = $"the file converted from {unit} to metres; the model's size, places and shape in Unity stay as they are"
                + (importer.meshCompression == ModelImporterMeshCompression.Off ? "" : ". Mesh Compression rounds its normals anew: the shading may change a little, within the error it has now");
            if (!apply)
            {
                report.Add(PrepareLevel.Changed, subject, ModelRequirements.UnitsCheck, message);
                yield break;
            }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            string failure = "it was stopped";
            var notes = FbxUnitsNotes.None;
            var steps = FbxUnits.WriteSteps(model, read.graph, f => failure = f, n => notes = n, sliced);
            try
            {
                while (true)
                {
                    try { if (!steps.MoveNext()) break; }
                    // Past a failed recovery the file may be another one: the run stops there.
                    catch (Exception ex) when (IsOfTheFile(ex) && !(ex is FbxUnits.RecoveryFailedException))
                    {
                        UvtLog.Warn($"[Prepare] Fix: '{model}' was not converted to metres: {ex.Message}");
                        failure = ex.Message;
                        break;
                    }
                    yield return steps.Current;
                }
            }
            finally { steps.Dispose(); }
            if (failure != null)
            {
                report.Add(PrepareLevel.Warning, subject, ModelRequirements.UnitsCheck, $"the file stays in {unit}: {failure}");
                yield break;
            }
            done();
            report.Add(PrepareLevel.Changed, subject, ModelRequirements.UnitsCheck, message);
            if ((notes & FbxUnitsNotes.Renumbered) != 0)
                report.Add(PrepareLevel.Warning, subject, ModelRequirements.UnitsCheck,
                    "Unity numbers the vertices of a mesh anew; its look is the same, but what another tool keeps by vertex number (vertex colours painted on an object in a scene) no longer fits it");
            if ((notes & FbxUnitsNotes.LightmapUv) != 0)
                report.Add(PrepareLevel.Warning, subject, ModelRequirements.LightmapUvCheck,
                    "Unity laid out the lightmap UV it generates anew at the import: bake the lighting of the scenes that use the model again");
#endif
        }

        // The scene of the model's file read (on a worker inside a job's sliced step) and its cleanup worked out; what it
        // leaves and why goes into the report at once. An ASCII or unreadable file is left as it is, with the reason.
        IEnumerator<float> PlanScene(string model, bool sliced, bool apply, Action<FbxScenePlan> take, PrepareReport report)
        {
            (FbxSceneGraph graph, string error) read = (null, null);
            using (var reading = ReadFile(model, sliced, r => read = r))
                while (reading.MoveNext()) yield return reading.Current;
            if (read.error != null)
            {
                report.Add(PrepareLevel.Unchanged, $"'{model}'", "Scene cleanup", $"the FBX's scene could not be read ({read.error}); it is left as it is");
                yield break;
            }
            // The open scenes with unsaved changes walked a few ms a step and the files that use the model read on a worker,
            // so the plan below finds them read.
            FileIdRebind.ProjectFiles project = null;
            if (sliced && read.graph != null)
            {
                using var users = FbxSceneCleanup.ReadProject(model, read.graph, scene, p => project = p);
                while (users.MoveNext()) yield return 0.05f;
                using var scenes = FbxSceneCleanup.ReadScenesAhead(model);
                while (scenes.MoveNext()) yield return 0.05f;
            }
            var plan = FbxSceneCleanup.PlanFor(model, read.graph, scene, apply, project);
            if (plan.refusal != null) report.Add(PrepareLevel.Unchanged, $"'{model}'", "Scene cleanup", plan.refusal);
            foreach (var (subject, check, message) in plan.kept) report.Add(PrepareLevel.Unchanged, subject, check, message);
            take(plan);
        }

        // The cleanup written; an error of the write is handed to `failed`, the file as it was.
        static IEnumerator<float> WriteScene(string model, FbxScenePlan plan, Action<FbxWriteOutcome> done, Action<string> failed, bool sliced)
        {
            var steps = FbxSceneCleanup.WriteSteps(model, plan, done, sliced);
            try
            {
                while (true)
                {
                    try { if (!steps.MoveNext()) yield break; }
                    catch (Exception ex) when (IsOfTheFile(ex))
                    {
                        UvtLog.Warn($"[Prepare] Fix: the scene of '{model}' was not cleaned: {ex.Message}");
                        failed(ex.Message);
                        yield break;
                    }
                    yield return steps.Current;
                }
            }
            finally { steps.Dispose(); }
        }

        static string F(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
