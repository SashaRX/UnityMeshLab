// ModelChecksAhead.cs — the checks of a model's meshes made before Validate asks for them, and what Fix has to
// mend on them. Welding every position and filing every edge of a dense model takes a second, and a chain
// plans in one step: in a job's run each mesh is copied into plain arrays first, one a step (MeshReading), and
// checked on a worker (MeshValidation, FixStep.FaultsOf) while the editor draws. ModelValidation takes what was
// found, word for word what it would find itself, and checks inline a mesh nothing was found ahead for: in
// batch mode, or when the mesh or the requirements changed in between; Fix does the same. Made anew before each
// check of a run and dropped at the end of the target's turn (PrepareJob).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class ModelChecksAhead
    {
        // So many vertices and indices are copied before a worker checks them: small meshes do not wait for a worker
        // each, and the copies of a large model are never all held at once.
        const int CheckedAtOnce = 200000;

        // A mesh copied and not checked yet: what is found on it is kept under it, with the state it was read in.
        readonly struct Reading
        {
            internal readonly (Mesh mesh, bool collision) of;
            internal readonly (int edits, int vertices, Hash128 asset) state;
            internal readonly MeshReading arrays;
            /// <summary>Whether Validate checks the mesh, and whether Fix looks at it.</summary>
            internal readonly bool check, fix;

            internal Reading(Mesh mesh, bool collision, MeshReading arrays, bool check, bool fix)
            {
                of = (mesh, collision);
                state = StateOf(mesh);
                this.arrays = arrays;
                this.check = check;
                this.fix = fix;
            }
        }

        // What was found on a mesh: Validate's lines and what Fix has to mend, each null when it was not asked for.
        static readonly Dictionary<(Mesh mesh, bool collision), ((int edits, int vertices, Hash128 asset) state, PrepareReport report, MeshFaults? faults)> found =
            new Dictionary<(Mesh mesh, bool collision), ((int edits, int vertices, Hash128 asset) state, PrepareReport report, MeshFaults? faults)>();
        // The requirements they were checked against, by value: what is asked for later may have been edited since.
        static string checkedAgainst;

        /// <summary>What the plans of <paramref name="chain"/> read of the target's meshes: its Validate and its Fix, each where the run has it.</summary>
        internal static IEnumerator<float> Steps(PrepareTarget target, PrepareChain chain, float progress)
        {
            var fix = chain.Steps.OfType<FixStep>().FirstOrDefault();
            string model = fix == null ? null : target.ModelPath;
            var toFix = fix != null && FixStep.SkipReason(model) == null ? fix.Meshes(model) : null;
            return Steps(target, chain.Steps.OfType<ValidateStep>().FirstOrDefault()?.Requirements, progress, toFix);
        }

        /// <summary>
        /// Inside a job's sliced step: the meshes Validate checks of <paramref name="target"/> (none without
        /// <paramref name="requirements"/>) and those Fix looks at (<paramref name="toFix"/>, <see cref="FixStep.Meshes"/>), read
        /// a mesh a step and checked on a worker while the editor draws, so that <see cref="Take"/> and <see cref="Faults"/>
        /// find them done. What was found before is dropped.
        /// </summary>
        internal static IEnumerator<float> Steps(PrepareTarget target, ModelRequirements requirements, float progress,
            IReadOnlyCollection<(Mesh mesh, bool collision)> toFix = null)
        {
            Forget();
            var meshes = MeshesOf(target, requirements != null, toFix);
            if (requirements != null)
            {
                checkedAgainst = JsonUtility.ToJson(requirements);
                // A copy: the settings can be edited while the worker reads them.
                requirements = JsonUtility.FromJson<ModelRequirements>(checkedAgainst);
            }
            var batch = new List<Reading>();
            int size = 0;
            for (int i = 0; i < meshes.Count; i++)
            {
                var (mesh, collision, check, fix) = meshes[i];
                var arrays = mesh == null ? null : Read(mesh, collision, check ? requirements : null, fix);
                if (arrays != null)
                {
                    batch.Add(new Reading(mesh, collision, arrays, check, fix));
                    size += arrays.Size;
                }
                yield return progress;
                if (batch.Count == 0 || (size < CheckedAtOnce && i + 1 < meshes.Count)) continue;

                var read = batch;
                batch = new List<Reading>();
                size = 0;
                using var wait = UiJob.Wait("Checking meshes", token => Check(read, requirements, token), results => Keep(read, results), progress);
                while (wait.MoveNext()) yield return wait.Current;
            }
        }

        // The meshes Validate checks, then those of the model's file that Fix looks at and Validate does not (no node of the
        // target uses them, or it is off in this run), each once with who asks about it.
        static List<(Mesh mesh, bool collision, bool check, bool fix)> MeshesOf(PrepareTarget target, bool check, IReadOnlyCollection<(Mesh mesh, bool collision)> toFix)
        {
            var fix = new HashSet<(Mesh mesh, bool collision)>(toFix ?? Array.Empty<(Mesh mesh, bool collision)>());
            var meshes = new List<(Mesh mesh, bool collision, bool check, bool fix)>();
            var root = target.Kind == PrepareTargetKind.SceneObject ? target.SceneObject : AssetDatabase.LoadAssetAtPath<GameObject>(target.AssetPath);
            if (check && root != null)
                foreach (var (mesh, _, render) in ModelValidation.Uses(root)) meshes.Add((mesh, !render, true, fix.Remove((mesh, !render))));
            if (toFix != null) meshes.AddRange(toFix.Where(fix.Contains).Select(m => (m.mesh, m.collision, false, true)));
            return meshes;
        }

        /// <summary>
        /// Reports under <paramref name="subject"/> what was found ahead on <paramref name="mesh"/>; false when nothing was, or
        /// when the mesh or the requirements are not the ones it was checked with: the caller checks it then.
        /// </summary>
        internal static bool Take(Mesh mesh, string subject, bool collision, ModelRequirements requirements, PrepareReport report)
        {
            if (!found.TryGetValue((mesh, collision), out var ahead) || !ahead.state.Equals(StateOf(mesh))
                || checkedAgainst != JsonUtility.ToJson(requirements)) return false;
            if (ahead.report == null) return false;
            foreach (var line in ahead.report.Lines) report.Add(line.level, subject, line.check, line.message, line.details);
            return true;
        }

        /// <summary>What was found ahead on <paramref name="mesh"/> for Fix; null when nothing was, or when the mesh changed since: the step counts itself then.</summary>
        internal static MeshFaults? Faults(Mesh mesh, bool collision)
            => found.TryGetValue((mesh, collision), out var ahead) && ahead.state.Equals(StateOf(mesh)) ? ahead.faults : null;

        /// <summary>Drops what was found: the target's turn is over, and its meshes may be edited from here on.</summary>
        internal static void Forget()
        {
            found.Clear();
            checkedAgainst = null;
        }

        // A mesh whose Read/Write is off is read through a readable copy.
        static MeshReading Read(Mesh mesh, bool collision, ModelRequirements requirements, bool withLightmapUv)
        {
            Mesh readable;
            bool isCopy;
            try { readable = MeshAccess.Readable(mesh, out isCopy); }
            catch (Exception) { return null; /* left to the check, which says why it cannot be read */ }
            try { return new MeshReading(readable, collision, requirements, withLightmapUv); }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(readable); }
        }

        // On a worker: a report per mesh Validate checks, the lines without their subject, which is the node's to give, and
        // what there is to mend on each that Fix looks at.
        static List<(PrepareReport report, MeshFaults? faults)> Check(List<Reading> meshes, ModelRequirements requirements, CancellationToken token)
        {
            var results = new List<(PrepareReport report, MeshFaults? faults)>(meshes.Count);
            foreach (var mesh in meshes)
            {
                token.ThrowIfCancellationRequested();
                var report = mesh.check ? new PrepareReport(null) : null;
                if (mesh.check) MeshValidation.Check(mesh.arrays, null, requirements, report);
                results.Add((report, mesh.fix ? FixStep.FaultsOf(mesh.arrays) : (MeshFaults?)null));
            }
            return results;
        }

        // The copies are let go: only what was found on them is kept.
        static void Keep(List<Reading> meshes, List<(PrepareReport report, MeshFaults? faults)> results)
        {
            for (int i = 0; i < meshes.Count; i++) found[meshes[i].of] = (meshes[i].state, results[i].report, results[i].faults);
            meshes.Clear();
        }

        // What tells a mesh from itself after a reimport or an edit.
        static (int edits, int vertices, Hash128 asset) StateOf(Mesh mesh)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            return (EditorUtility.GetDirtyCount(mesh), mesh.vertexCount, string.IsNullOrEmpty(path) ? default : AssetDatabase.GetAssetDependencyHash(path));
        }
    }
}
