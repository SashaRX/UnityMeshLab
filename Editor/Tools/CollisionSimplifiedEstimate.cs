// CollisionSimplifiedEstimate.cs — what Simplified would make for the tab's settings, kept up to date while they
// change, so the tab shows the triangles before Generate. The source meshes are read on the main thread a mesh a
// step (a mesh made readable may be copied); the simplification runs on a worker once a setting has stopped
// changing, and one under way for older settings is cancelled between two meshes.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CollisionSimplifiedEstimate
    {
        // Seconds a setting stays unchanged before the estimate is made again (a slider being dragged).
        const double Settle = .3;

        internal struct Line
        {
            internal string mesh;
            internal int sourceTriangles, resultTriangles;
            /// <summary>meshoptimizer's own estimate with the flat cleanup and a remesh, in metres of the scene.</summary>
            internal float error;
            internal string failure;
        }

        sealed class Input
        {
            internal string name;
            internal Mesh mesh;
            internal float metres;
            internal Vector3[] positions;
            internal int[] indices;
            internal string error;
        }

        readonly List<Input> inputs = new List<Input>();
        int nextRead;
        string sourceKey;
        string shownKey, pendingKey, runningKey;
        double settleAt;
        Task<List<Line>> running;
        CancellationTokenSource cancel;
        CollisionSimplifier.Settings runningSettings;

        /// <summary>The estimate for <see cref="ShownSettings"/>; null before the first.</summary>
        internal List<Line> Lines { get; private set; }
        /// <summary>The settings the shown lines are for.</summary>
        internal CollisionSimplifier.Settings ShownSettings { get; private set; }
        /// <summary>Reading the meshes or estimating for settings other than the shown ones.</summary>
        internal bool Busy => nextRead < inputs.Count || running != null || pendingKey != null;

        /// <summary>
        /// The meshes to estimate, named, each with the metres a unit of it takes in the scene (its object's scale); a
        /// new set (another model, another source LOD) starts over.
        /// </summary>
        internal void SetSources(string key, IReadOnlyList<(Mesh mesh, string name, float metres)> meshes)
        {
            if (key == sourceKey) return;
            Stop();
            sourceKey = key;
            inputs.Clear();
            foreach (var (mesh, name, metres) in meshes) inputs.Add(new Input { mesh = mesh, name = name, metres = metres > 0 ? metres : 1f });
            nextRead = 0;
            Lines = null;
            shownKey = pendingKey = runningKey = null;
        }

        /// <summary>Advances the estimate for the settings, from the editor update; true when the lines changed.</summary>
        internal bool Step(CollisionSimplifier.Settings settings)
        {
            if (Collect()) return true;
            if (nextRead < inputs.Count) { Read(inputs[nextRead++]); return false; }
            string key = Key(settings);
            if (key == shownKey)
            {
                // Back to the settings shown: what was waiting or running for others is not wanted any more.
                pendingKey = null;
                if (running != null) Stop();
                return false;
            }
            if (key == runningKey) { pendingKey = null; return false; }
            double now = EditorApplication.timeSinceStartup;
            if (pendingKey != key) { pendingKey = key; settleAt = now + Settle; return false; }
            if (now < settleAt) return false;
            pendingKey = null;
            Start(settings, key);
            return false;
        }

        /// <summary>Stops the estimate under way; what is shown stays.</summary>
        internal void Stop()
        {
            cancel?.Cancel();
            cancel?.Dispose();
            cancel = null;
            running = null;
            runningKey = null;
        }

        static string Key(CollisionSimplifier.Settings s) => string.Join("|",
            s.targetTriangles.ToString(CultureInfo.InvariantCulture), s.maxError.ToString("R", CultureInfo.InvariantCulture),
            s.featureAngle.ToString("R", CultureInfo.InvariantCulture), s.targetRatio.ToString("R", CultureInfo.InvariantCulture),
            ((int)s.openMeshes).ToString(CultureInfo.InvariantCulture));

        static void Read(Input input)
        {
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                if (input.mesh == null) { input.error = "The mesh is gone"; return; }
                readable = MeshAccess.Readable(input.mesh, out isCopy);
                if (!CollisionMeshBuilder.ValidateSource(readable, out input.error)) return;
                CollisionMeshBuilder.ExtractMeshData(readable, out input.positions, out input.indices);
            }
            finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
        }

        void Start(CollisionSimplifier.Settings settings, string key)
        {
            Stop();
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            var work = inputs.ToArray();
            runningKey = key;
            runningSettings = settings;
            running = Task.Run(() => Estimate(work, settings, token), token);
        }

        bool Collect()
        {
            if (running == null || !running.IsCompleted) return false;
            var task = running;
            string key = runningKey;
            running = null;
            runningKey = null;
            cancel?.Dispose();
            cancel = null;
            if (task.Status != TaskStatus.RanToCompletion) return false;
            Lines = task.Result;
            ShownSettings = runningSettings;
            shownKey = key;
            return true;
        }

        static List<Line> Estimate(Input[] inputs, CollisionSimplifier.Settings settings, CancellationToken token)
        {
            var lines = new List<Line>(inputs.Length);
            foreach (var input in inputs)
            {
                token.ThrowIfCancellationRequested();
                var line = new Line { mesh = input.name };
                if (input.positions == null) { line.failure = input.error ?? "Not readable"; lines.Add(line); continue; }
                try
                {
                    var result = CollisionSimplifier.Simplify(input.positions, input.indices, settings);
                    line.sourceTriangles = result.sourceTriangles;
                    if (result.ok)
                    {
                        line.resultTriangles = result.indices.Length / 3;
                        line.error = result.resultError * input.metres;
                    }
                    else line.failure = result.error;
                }
                catch (InvalidOperationException e) when (CollisionMeshBuilder.IsNativeLoadFailure(e.InnerException))
                {
                    line.failure = e.Message;
                    // An estimate for every change of a setting: Generate says it once, in full.
                    UvtLog.Verbose("[Collision] " + e.InnerException.Message);
                }
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>The lines as the tab words them: the total first, then a mesh a line when there are several.</summary>
        internal static List<(UiState state, string text)> Words(List<Line> lines, CollisionSimplifier.Settings settings)
        {
            var words = new List<(UiState, string)>();
            if (lines == null) return words;
            int source = 0, result = 0, made = 0, over = 0;
            float error = 0;
            foreach (var line in lines)
            {
                if (line.failure != null) continue;
                made++;
                source += line.sourceTriangles;
                result += line.resultTriangles;
                error = Mathf.Max(error, line.error);
                if (OverBudget(line, settings)) over++;
            }
            if (made > 0)
                words.Add((over > 0 ? UiState.Warning : UiState.Ok, string.Format(CultureInfo.InvariantCulture,
                    "{0:N0} triangles in {1} (from {2:N0}), at most {3} off", result,
                    made == 1 ? "1 mesh" : made + " meshes", source, CollisionReport.Length(error))));
            if (over > 0)
                words.Add((UiState.Warning, $"{(over == 1 ? "1 mesh needs" : over + " meshes need")} more than {settings.targetTriangles} triangles to stay within Max Error: raise Max Error in Fine-tuning to reach the budget"));
            if (lines.Count > 1 || made == 0)
                foreach (var line in lines)
                    words.Add(line.failure != null
                        ? (UiState.Error, $"{line.mesh}: {line.failure}")
                        : (OverBudget(line, settings) ? UiState.Warning : UiState.Ok, string.Format(CultureInfo.InvariantCulture,
                            "{0}: {1:N0} → {2:N0} triangles", line.mesh, line.sourceTriangles, line.resultTriangles)));
            return words;
        }

        // Past the budget by more than the few triangles the flat cleanup and the collapse order leave over.
        internal static bool OverBudget(Line line, CollisionSimplifier.Settings settings) =>
            settings.targetTriangles > 0 && line.failure == null && line.resultTriangles > settings.targetTriangles * 1.1f + 2;
    }
}
