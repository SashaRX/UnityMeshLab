// ModelFileReads.cs — what Prepare reads from a model's FBX itself (its smoothing elements, its
// concave polygons, its scene for Fix), read once per version of the file and kept. A tab reads them ahead on a worker
// (Prefetch, inside a sliced step) so the checks on the main thread find them read; batch mode and
// tests read them where the check runs.

using System;
using System.Collections.Generic;
using System.IO;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelFileReads
    {
        // A file's version: its length and its write time. A changed file is read again.
        readonly struct Stamp : IEquatable<Stamp>
        {
            readonly long length, ticks;
            Stamp(long length, long ticks) { this.length = length; this.ticks = ticks; }
            internal static Stamp Of(string physical)
            {
                var info = new FileInfo(physical);
                return new Stamp(info.Length, info.LastWriteTimeUtc.Ticks);
            }
            public bool Equals(Stamp other) => length == other.length && ticks == other.ticks;
            public override bool Equals(object obj) => obj is Stamp other && Equals(other);
            public override int GetHashCode() => length.GetHashCode() * 31 + ticks.GetHashCode();
        }

        const int Kept = 32;
        static readonly object gate = new object();
        // Keyed by the physical path and what is read; the oldest let go past Kept.
        static readonly Dictionary<(string path, string what), (Stamp stamp, object value)> kept =
            new Dictionary<(string path, string what), (Stamp stamp, object value)>();
        static readonly Queue<(string path, string what)> order = new Queue<(string path, string what)>();

        const string SmoothingRead = "smoothing";
        const string ConcaveRead = "concave";
        const string SceneRead = "scene";

        /// <summary>The FBX's scene and unit for Fix's Scene Cleanup and its conversion to metres (FbxSceneCleanup.Read: null for an
        /// ASCII file), read once per version of the file; the maps that stand for its embedded images are other files, looked at each time.</summary>
        internal static FbxSceneGraph Scene(string physical)
        {
            var read = Read(physical, SceneRead, FbxSceneCleanup.Read);
            var now = FbxSceneCleanup.WithMapsNow(read, physical);
            if (ReferenceEquals(now, read)) return read;
            lock (gate)
                if (kept.TryGetValue((physical, SceneRead), out var hit) && ReferenceEquals(hit.value, read)) kept[(physical, SceneRead)] = (hit.stamp, now);
            return now;
        }

        /// <summary>The FBX's smoothing element per mesh name (FbxUvSetNames.ReadLayers), read once per version of the file.</summary>
        internal static Dictionary<string, bool> Smoothing(string physical)
            => Read(physical, SmoothingRead, p => FbxUvSetNames.ReadLayers(p).smoothing);

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        /// <summary>The concave polygons per mesh name (FbxPolygonChecks.ConcavePolygons), read once per version of the file.</summary>
        internal static Dictionary<string, int> Concave(string physical)
            => Read(physical, ConcaveRead, FbxPolygonChecks.ConcavePolygons);
#endif

        // A reader's result for the file as it is now: kept, or read (on whatever thread calls) and kept.
        // A read that throws keeps nothing; the caller hears the error, as before.
        internal static T Read<T>(string physical, string what, Func<string, T> read) where T : class
        {
            var stamp = Stamp.Of(physical);
            var key = (physical, what);
            lock (gate)
                if (kept.TryGetValue(key, out var hit) && hit.stamp.Equals(stamp)) return (T)hit.value;
            var value = read(physical);
            lock (gate)
            {
                if (!kept.ContainsKey(key)) order.Enqueue(key);
                kept[key] = (stamp, value);
                while (order.Count > Kept) kept.Remove(order.Dequeue());
            }
            return value;
        }

        /// <summary>
        /// Inside a job's sliced step: the reads Prepare's file checks make of the model at <paramref name="modelPath"/>,
        /// made on a worker while the editor draws, so the checks on the main thread find them kept. A read that fails is
        /// left to the check, which reports it. Nothing for a path that is no FBX, nor for a read whose check is off in
        /// <paramref name="chain"/> (Validate off this run, or its level Off).
        /// </summary>
        internal static IEnumerator<float> Prefetch(string modelPath, PrepareChain chain, float progress)
        {
            if (string.IsNullOrEmpty(modelPath) || !modelPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) yield break;
            // Only the reads the run's checks make: none when Validate is off this run, each one its level turns on.
            ModelRequirements requirements = null;
            bool scene = false, cleanup = false;
            foreach (var step in chain.Steps)
            {
                if (step is ValidateStep validate) requirements = validate.Requirements;
                if (step is not FixStep fix) continue;
                cleanup |= fix.Scene != FbxSceneFaults.None;
                scene |= cleanup || fix.Metres;
            }
            bool smoothing = requirements != null && requirements.smoothingGroups != RequirementLevel.Off;
            bool concave = requirements != null && requirements.concaveFaces != RequirementLevel.Off;
            if (!smoothing && !concave && !scene) yield break;
            string physical = AssetFilePath.Physical(modelPath);
            if (!File.Exists(physical)) yield break;
            using var wait = UiJob.Wait("Reading " + Path.GetFileName(modelPath), _ =>
            {
                try { if (smoothing) Smoothing(physical); } catch (Exception) { }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                try { if (concave) Concave(physical); } catch (Exception) { }
#endif
                try { if (scene) Scene(physical); } catch (Exception) { /* a failed prefetch is read again where it is needed */ }
                return true;
            }, _ => { }, progress);
            while (wait.MoveNext()) yield return wait.Current;
            if (!cleanup) yield break;
            // Fix's Scene Cleanup also asks whether an open scene with unsaved changes uses the model: walked a few ms a
            // step here, the plan finds the answer while no object changes (FbxSceneCleanup.ReadScenesAhead).
            // Best effort, as the reads above: a walk that fails leaves no answer, and the plan walks the scenes itself.
            using var scenes = FbxSceneCleanup.ReadScenesAhead(modelPath);
            while (true)
            {
                bool more;
                try { more = scenes.MoveNext(); }
                catch (Exception) { more = false; }
                if (!more) yield break;
                yield return progress;
            }
        }

        /// <summary>Tests: forget what was read.</summary>
        internal static void Forget()
        {
            lock (gate) { kept.Clear(); order.Clear(); }
        }
    }
}
