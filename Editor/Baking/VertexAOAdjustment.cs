// VertexAOAdjustment.cs: the Adjust settings of the Baking tab put over a result baked before: the face values blended
// in, the two smoothings, the levels, and the lower LODs' values taken from LOD0's surface. What takes long is worked
// out on a worker over arrays read a few ms a tick, once for a result and only when a setting needs them, and the last
// settings asked for win. What is quick (Brightness and Contrast over values smoothed before) is there when Ask returns.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>The settings of the Baking tab's Adjust box.</summary>
    internal struct VertexAOAdjustSettings
    {
        // How far a vertex goes to the value corrected for its buried faces.
        internal float faceArea;
        internal int surfacePasses, spacePasses;
        internal float surfaceStrength, spaceStrength, spaceRadius;
        internal bool crossHardEdges, crossUvSeams;
        internal float brightness, contrast;
        // The lower LODs take LOD0's values.
        internal bool matchLods;

        internal readonly bool Smooths => surfacePasses > 0 || spacePasses > 0;

        // What the values before the levels hang on.
        internal readonly (float, int, float, bool, bool, int, float, float) Smoothing =>
            (faceArea, surfacePasses, surfaceStrength, crossHardEdges, crossUvSeams, spacePasses, spaceStrength, spaceRadius);
    }

    /// <summary>How a mesh of the result stands in the model now.</summary>
    internal readonly struct VertexAOPlace
    {
        internal readonly Matrix4x4 toModel;
        internal readonly Vector3 scale;
        internal readonly int lodIndex;

        /// <param name="toModel">From the mesh into the frame the LODs are matched in.</param>
        /// <param name="scale">Its scale in the scene: a radius in metres is one on a scaled object too.</param>
        /// <param name="lodIndex">The LOD it is shown on.</param>
        internal VertexAOPlace(Matrix4x4 toModel, Vector3 scale, int lodIndex)
        {
            this.toModel = toModel;
            this.scale = scale;
            this.lodIndex = lodIndex;
        }
    }

    internal sealed class VertexAOAdjustment
    {
        // Up to here the levels and the LODs' values are a few ms, and are not worth a tick's wait.
        const int AtOnceVertices = 300_000;
        // A run whose settings are no longer the last ones ends by itself within this: a slider being dragged shows what it
        // does. One that takes longer is cut short.
        const long LiveMilliseconds = 300;

        // A mesh of the result, its baked values, and its arrays once a smoothing asked for them.
        sealed class Part
        {
            internal Mesh mesh;
            internal float[] raw, faces;
            internal bool read;
            internal Vector3[] positions, normals;
            internal Vector2[] uv;
            internal int[] triangles;
            VertexSmoothing.EdgeLinks links;
            (bool hardEdges, bool uvSeams) linksCross;

            // What the smoothing over the surface works over: kept while its two switches stand, for a slider being dragged.
            // Asked for on the worker alone, one run at a time.
            internal VertexSmoothing.EdgeLinks Links(bool crossHardEdges, bool crossUvSeams)
            {
                if (links != null && linksCross == (crossHardEdges, crossUvSeams)) return links;
                linksCross = (crossHardEdges, crossUvSeams);
                return links = new VertexSmoothing.EdgeLinks(triangles, raw.Length, positions, normals, uv, crossHardEdges, crossUvSeams);
            }
        }

        // One calculation on the worker: what it is given and what it gives back.
        sealed class Run
        {
            internal VertexAOAdjustSettings settings;
            internal Vector3[] scales;
            internal VertexPaintMesh[] lods;
            internal VertexLodMatch.Sample[][] map;
            internal float[][] smoothed, values;
            internal readonly Stopwatch age = Stopwatch.StartNew();
            internal volatile bool superseded;
        }

        readonly Dictionary<Mesh, float[]> result;
        readonly Part[] parts;
        readonly int vertices;
        readonly Func<IReadOnlyList<Mesh>, VertexAOPlace?[]> places;
        readonly Action<Dictionary<Mesh, float[]>> done;
        readonly Action<Exception> failed;
        readonly UiPreviewScheduler.Work work;

        VertexAOAdjustSettings wanted;
        // The values before the levels, and what they were made with.
        float[][] smoothed;
        VertexAOAdjustSettings smoothedBy;
        Vector3[] smoothedAt;
        // The map from the lower LODs to LOD0's surface: made once for a result, null where it has one LOD.
        VertexLodMatch.Sample[][] map;
        bool mapped;
        VertexPaintMesh[] lods;
        IEnumerator<bool> reading;
        Run run;
        Task task;
        volatile bool dropped;

        /// <param name="raw">The values as baked, by mesh.</param>
        /// <param name="faces">The values corrected for buried faces, where the bake made them.</param>
        /// <param name="places">Asked on the main thread how the meshes stand; null for one no object shows any more.</param>
        /// <param name="done">Takes the adjusted values, a dictionary of its own each time; before Ask returns or in a later tick.</param>
        /// <param name="failed">Told why the values could not be worked out.</param>
        internal VertexAOAdjustment(Dictionary<Mesh, float[]> raw, Dictionary<Mesh, float[]> faces,
            Func<IReadOnlyList<Mesh>, VertexAOPlace?[]> places, Action<Dictionary<Mesh, float[]>> done, Action<Exception> failed)
        {
            result = raw;
            parts = raw.Where(baked => baked.Value != null).Select(baked => new Part
            {
                mesh = baked.Key, raw = baked.Value,
                faces = faces != null && faces.TryGetValue(baked.Key, out var corrected) ? corrected : null,
            }).ToArray();
            vertices = parts.Sum(part => part.raw.Length);
            this.places = places;
            this.done = done;
            this.failed = failed;
            work = new UiPreviewScheduler.Work(Step);
        }

        /// <summary>The values handed out are not those of the last settings asked for: they are being worked out.</summary>
        internal bool Pending { get; private set; }
        /// <summary>They could not be worked out.</summary>
        internal bool Failed { get; private set; }

        /// <summary>It is the adjustment of this result.</summary>
        internal bool IsOf(Dictionary<Mesh, float[]> raw) => ReferenceEquals(result, raw);

        /// <summary>Asks for the result with <paramref name="settings"/>, instead of with any asked for before.</summary>
        internal void Ask(VertexAOAdjustSettings settings)
        {
            wanted = settings;
            Failed = false;
            Pending = true;
            if (run != null) run.superseded = true;
            try { if (!GiveAtOnce()) work.Schedule(); }
            catch (Exception ex) { Fail(ex); }
        }

        /// <summary>Nothing more is wanted of it.</summary>
        internal void Drop()
        {
            dropped = true;
            Pending = false;
            work.Cancel();
            reading = null;
        }

        /// <summary>The values with the levels alone, for a new result to be seen while the rest is worked out.</summary>
        internal Dictionary<Mesh, float[]> Levelled()
        {
            var plain = new VertexAOAdjustSettings { faceArea = wanted.faceArea };
            return Named(Finish(wanted, Smooth(plain, null, null), null));
        }

        UiPreviewScheduler.Result Step(long until)
        {
            try
            {
                using (UiHoldMeter.Measure("Vertex AO: the adjustment"))
                {
                    if (task != null)
                    {
                        if (!task.IsCompleted) return UiPreviewScheduler.Result.Wait;
                        Take();
                    }
                    if (!Pending || GiveAtOnce()) return UiPreviewScheduler.Result.Done;
                    while (ToRead)
                    {
                        reading ??= Reading();
                        if (!reading.MoveNext()) reading = null;
                        if (Stopwatch.GetTimestamp() >= until) return UiPreviewScheduler.Result.Continue;
                    }
                    Start();
                }
                return UiPreviewScheduler.Result.Wait;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return UiPreviewScheduler.Result.Done;
            }
        }

        void Fail(Exception ex)
        {
            reading = null;
            Pending = false;
            Failed = true;
            failed(ex);
        }

        // ── The meshes, on the main thread ──

        bool ToRead => wanted.Smooths && parts.Any(part => !part.read) || wanted.matchLods && !mapped && lods == null;

        IEnumerator<bool> Reading()
        {
            if (wanted.Smooths)
                foreach (var part in parts)
                {
                    if (part.read) continue;
                    Read(part);
                    yield return true;
                }
            if (!wanted.matchLods || mapped || lods != null) yield break;
            var at = PlacesNow();
            var read = new VertexPaintMesh[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!(at[i] is VertexAOPlace place) || parts[i].mesh == null) continue;
                read[i] = VertexPaintMesh.Read(parts[i].mesh, place.toModel, place.lodIndex, i);
                yield return true;
            }
            lods = read;
        }

        static void Read(Part part)
        {
            // Deleted since the bake: its values stay as they are until the tab lets go of them.
            if (part.mesh == null) { part.read = true; return; }
            var mesh = MeshAccess.Readable(part.mesh, out bool isCopy);
            try
            {
                part.positions = mesh.vertices;
                part.normals = mesh.normals;
                part.triangles = mesh.triangles;
                var uv = new List<Vector2>();
                mesh.GetUVs(0, uv);
                part.uv = uv.Count == part.positions.Length ? uv.ToArray() : null;
                // Only now: a read that failed is tried again with the next change, never taken for a mesh with nothing to smooth.
                part.read = true;
            }
            finally { if (isCopy) Object.DestroyImmediate(mesh); }
        }

        VertexAOPlace?[] PlacesNow() => places(parts.Select(part => part.mesh).ToList());

        Vector3[] ScalesNow() => PlacesNow().Select(place => place?.scale ?? Vector3.one).ToArray();

        // ── At once, or on a worker ──

        // The levels and the LODs' values over what is there: false where something has to be read or smoothed first.
        bool GiveAtOnce()
        {
            // One LOD has nothing to take its values from.
            if (wanted.matchLods && !mapped)
                mapped = PlacesNow().Where(place => place.HasValue).Select(place => place.Value.lodIndex).Distinct().Count() < 2;
            if (vertices > AtOnceVertices || wanted.matchLods && !mapped) return false;
            var scales = wanted.spacePasses > 0 ? ScalesNow() : null;
            if (!IsSmoothed(scales))
            {
                if (wanted.Smooths) return false;
                Keep(Smooth(wanted, null, null), wanted, null);
            }
            Give(Finish(wanted, smoothed, map), true);
            return true;
        }

        bool IsSmoothed(Vector3[] scales) => smoothed != null && smoothedBy.Smoothing.Equals(wanted.Smoothing) &&
            (scales == null || smoothedAt != null && scales.SequenceEqual(smoothedAt));

        void Keep(float[][] values, in VertexAOAdjustSettings by, Vector3[] at)
        {
            smoothed = values;
            smoothedBy = by;
            smoothedAt = at;
        }

        void Give(float[][] values, bool last)
        {
            Pending = !last;
            done(Named(values));
        }

        Dictionary<Mesh, float[]> Named(float[][] values)
        {
            var named = new Dictionary<Mesh, float[]>();
            for (int i = 0; i < parts.Length; i++) named[parts[i].mesh] = values[i];
            return named;
        }

        void Start()
        {
            var scales = wanted.spacePasses > 0 ? ScalesNow() : null;
            var next = run = new Run
            {
                settings = wanted, scales = scales, smoothed = IsSmoothed(scales) ? smoothed : null,
                map = map, lods = wanted.matchLods && !mapped ? lods : null,
            };
            task = Task.Run(() => Work(next));
        }

        // A finished run. One whose settings are no longer the last is shown too, and the next follows it.
        void Take()
        {
            var ended = run;
            var over = task;
            run = null;
            task = null;
            if (over.IsFaulted) throw over.Exception.GetBaseException();
            if (ended.lods != null)
            {
                map = ended.map;
                mapped = true;
                lods = null;
            }
            if (!Pending || ended.values == null) return;
            Keep(ended.smoothed, ended.settings, ended.scales);
            Give(ended.values, !ended.superseded);
        }

        // ── The values, on a worker or at once ──

        void Work(Run now)
        {
            // Good for every setting: only a result let go of cuts it short.
            if (now.lods != null) now.map = VertexLodMatch.Map(now.lods, () => dropped);
            bool CutShort() => dropped || now.superseded && now.age.ElapsedMilliseconds > LiveMilliseconds;
            now.smoothed ??= Smooth(now.settings, now.scales, CutShort);
            if (now.smoothed != null) now.values = Finish(now.settings, now.smoothed, now.map);
        }

        // The face values blended in, then both smoothings, the second over the first; null when it was cut short.
        float[][] Smooth(in VertexAOAdjustSettings by, Vector3[] scales, Func<bool> cutShort)
        {
            var values = new float[parts.Length][];
            for (int i = 0; i < parts.Length; i++)
            {
                if (cutShort != null && cutShort()) return null;
                var part = parts[i];
                var own = VertexChannels.Blend(part.raw, part.faces, by.faceArea);
                bool shaped = part.positions != null && part.positions.Length == own.Length;
                if (shaped && by.surfacePasses > 0)
                    own = part.Links(by.crossHardEdges, by.crossUvSeams).Blur(own, by.surfacePasses, by.surfaceStrength);
                if (shaped && by.spacePasses > 0)
                    own = VertexSmoothing.Space(own, Scaled(part.positions, scales[i]), by.spacePasses, by.spaceStrength, by.spaceRadius, cutShort);
                if (own == null) return null;
                values[i] = own;
            }
            return values;
        }

        static Vector3[] Scaled(Vector3[] positions, Vector3 scale)
        {
            if (scale == Vector3.one) return positions;
            var scaled = new Vector3[positions.Length];
            for (int i = 0; i < scaled.Length; i++) scaled[i] = Vector3.Scale(positions[i], scale);
            return scaled;
        }

        static float[][] Finish(in VertexAOAdjustSettings by, float[][] smoothed, VertexLodMatch.Sample[][] map)
        {
            var values = smoothed.Select(own => (float[])own.Clone()).ToArray();
            if (!Mathf.Approximately(by.brightness, 0f) || !Mathf.Approximately(by.contrast, 1f))
                foreach (var own in values) VertexChannels.Levels(own, by.brightness, by.contrast);
            if (by.matchLods) VertexLodMatch.Apply(map, values);
            return values;
        }
    }
}
