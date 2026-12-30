// LodSourceCache.cs — what the LOD core reads of a source kept between runs, so a run made
// again on each change of the settings (the LOD Gen tab's live preview) reads each mesh once
// and builds its features and its measure once: the mesh's arrays on the main thread, the
// features (by the settings they were found with) and the measure on the worker.

using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class LodSourceCache
    {
        // Main thread only.
        readonly Dictionary<int, (string stamp, LodMeshSource source)> sources = new Dictionary<int, (string, LodMeshSource)>();
        // Worker: under the lock. One set of features a mesh, the last settings asked for.
        readonly object gate = new object();
        readonly Dictionary<int, (LodFeatures.Settings settings, LodSurface surface, LodFeatures features)> features =
            new Dictionary<int, (LodFeatures.Settings, LodSurface, LodFeatures)>();
        readonly Dictionary<int, (LodSurface surface, LodDistance distance)> distances = new Dictionary<int, (LodSurface, LodDistance)>();
        // What a build of a mesh's features or measure holds: one mesh at two sizes is two sources reduced side by side, and
        // the second takes what the first built.
        readonly Dictionary<int, object> building = new Dictionary<int, object>();

        /// <summary>How many sources were read (not found kept): a test sees a run made again read nothing.</summary>
        internal int Reads { get; private set; }

        /// <summary>
        /// Main thread: <paramref name="mesh"/> as read, read now when it was not, its <see cref="Stamp"/> changed or its
        /// submeshes are shown in other materials (<see cref="LodMeshSource.MaterialOf"/>).
        /// </summary>
        internal LodMeshSource Source(Mesh mesh, int[] materialOf = null)
        {
            int id = mesh.SessionId();
            string stamp = Stamp(mesh);
            if (materialOf != null) stamp += "/" + string.Join(",", materialOf);
            if (sources.TryGetValue(id, out var kept) && kept.stamp == stamp) return kept.source;
            var source = new LodMeshSource(mesh, materialOf);
            Reads++;
            sources[id] = (stamp, source);
            lock (gate)
            {
                // Features and measures of the old contents go with them.
                features.Remove(id);
                distances.Remove(id);
            }
            return source;
        }

        /// <summary>
        /// Main thread, cheap: what tells a mesh's contents from before without reading its arrays: its counts, its
        /// bounds, submesh topology/ranges and how often the editor marked it changed. An edit in place that keeps all of them (UVs moved
        /// without a dirty mark) goes unseen.
        /// </summary>
        internal static string Stamp(Mesh mesh)
        {
            if (mesh == null) return "-";
            var stamp = new System.Text.StringBuilder();
            stamp.Append(mesh.vertexCount).Append('/').Append(mesh.subMeshCount);
            for (int i = 0; i < mesh.subMeshCount; i++)
                stamp.Append('/').Append(mesh.GetIndexCount(i)).Append('/').Append((int)mesh.GetTopology(i))
                    .Append('/').Append(mesh.GetBaseVertex(i)).Append('/').Append(mesh.GetIndexStart(i));
            var b = mesh.bounds;
            foreach (float v in new[] { b.center.x, b.center.y, b.center.z, b.extents.x, b.extents.y, b.extents.z })
                stamp.Append('/').Append(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            stamp.Append('/').Append(UnityEditor.EditorUtility.GetDirtyCount(mesh));
            return stamp.ToString();
        }

        /// <summary>
        /// As <see cref="Stamp"/>, by the same facts, folded into <paramref name="hash"/> as a number: for a key over all the
        /// meshes of a model that is made many times a second while nothing changes, and leaves no garbage.
        /// </summary>
        internal static ulong StampHash(Mesh mesh, ulong hash)
        {
            if (mesh == null) return Fold(hash, 0);
            hash = Fold(Fold(hash, (uint)mesh.vertexCount), (uint)mesh.subMeshCount);
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                hash = Fold(hash, mesh.GetIndexCount(i));
                hash = Fold(hash, (uint)mesh.GetTopology(i));
                hash = Fold(hash, mesh.GetBaseVertex(i));
                hash = Fold(hash, mesh.GetIndexStart(i));
            }
            var bounds = mesh.bounds;
            for (int axis = 0; axis < 3; axis++)
            {
                hash = Fold(hash, (uint)System.BitConverter.SingleToInt32Bits(bounds.center[axis]));
                hash = Fold(hash, (uint)System.BitConverter.SingleToInt32Bits(bounds.extents[axis]));
            }
            return Fold(hash, (uint)UnityEditor.EditorUtility.GetDirtyCount(mesh));
        }

        static ulong Fold(ulong hash, uint value) { unchecked { return (hash ^ value) * 1099511628211UL; } }

        /// <summary>Any thread: the features of a source read by <see cref="Source"/>, found again only when its settings changed.</summary>
        internal LodFeatures Features(int meshId, LodSurface surface, LodFeatures.Settings settings, CancellationToken cancel)
        {
            lock (Building(meshId))
            {
                lock (gate)
                    if (features.TryGetValue(meshId, out var kept) && kept.surface == surface && Same(kept.settings, settings)) return kept.features;
                // Built outside the gate: a cancelled build throws and keeps nothing.
                var built = new LodFeatures(surface, settings, cancel);
                lock (gate) features[meshId] = (settings, surface, built);
                return built;
            }
        }

        /// <summary>Any thread: the measure the levels of a source are held to, built once.</summary>
        internal LodDistance Distance(int meshId, LodSurface surface)
        {
            lock (Building(meshId))
            {
                lock (gate)
                    if (distances.TryGetValue(meshId, out var kept) && kept.surface == surface) return kept.distance;
                var built = LodChain.Distance(surface);
                lock (gate) distances[meshId] = (surface, built);
                return built;
            }
        }

        object Building(int meshId)
        {
            lock (gate)
            {
                if (building.TryGetValue(meshId, out var held)) return held;
                held = new object();
                building.Add(meshId, held);
                return held;
            }
        }

        /// <summary>Main thread: everything goes (another model, a mesh edited in place).</summary>
        internal void Clear()
        {
            sources.Clear();
            lock (gate) { features.Clear(); distances.Clear(); building.Clear(); }
        }

        static bool Same(LodFeatures.Settings a, LodFeatures.Settings b) =>
            Mathf.Approximately(a.shapeAngle, b.shapeAngle) && Mathf.Approximately(a.colorThreshold, b.colorThreshold) && a.uv2Seams == b.uv2Seams;
    }
}
