using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    // Shared, read-only inspection of the actual displayed mesh. UVs are optional.
    internal sealed class MeshInspection : IDisposable
    {
        const string RangeFormat = "0.###";
        readonly Dictionary<int, Mesh> copies = new Dictionary<int, Mesh>();
        readonly Dictionary<int, string> reports = new Dictionary<int, string>();
        readonly Dictionary<int, int> supportedModes = new Dictionary<int, int>();
        readonly Dictionary<int, PickData> bvhs = new Dictionary<int, PickData>();
        // The triangles a pick reads and builds a tree of in the call it is asked in: a few milliseconds. Past them the
        // tree is built on a worker and the pick answered when it stands.
        internal const int PickTrianglesAtOnce = 4096;
        readonly PreviewWork<PickData> pickWork = new PreviewWork<PickData>("Inspect");

        // The model's meshes (every LOD, not only the one shown): their copies outlive a LOD switch, and the ones not
        // copied yet are copied ahead, a mesh a step in the preview budget, so a switch finds them made. By source id.
        readonly HashSet<int> kept = new HashSet<int>();
        readonly List<Mesh> keptMeshes = new List<Mesh>();
        // A model past either of these keeps no copies ahead: its copies would hold more memory than a switch saves.
        internal const int KeptMeshesMost = 1024;
        internal const long KeptVerticesMost = 4_000_000;
        readonly Queue<Mesh> ahead = new Queue<Mesh>();
        UiPreviewScheduler.Work aheadWork;

        readonly Action<IReadOnlyCollection<Mesh>> invalidateMany;
        public MeshInspection()
        {
            invalidateMany = _ => Clear();
            VertexChannels.Changed += Invalidate; VertexChannels.ManyChanged += invalidateMany;
        }

        /// <summary>
        /// The meshes of the model shown (all its LODs): their readable copies are kept while another LOD is shown and
        /// made ahead in the preview budget, so a LOD switch copies nothing in its draw. Replaces the meshes kept before.
        /// False when the meshes are past the limits and none is kept: the copies of a LOD not shown are then pruned.
        /// </summary>
        public bool Keep(IEnumerable<Mesh> meshes)
        {
            kept.Clear(); keptMeshes.Clear();
            long vertices = 0;
            foreach (var mesh in meshes)
            {
                if (!mesh || mesh.isReadable || kept.Contains(mesh.SessionId())) continue;
                // A level's thousands of meshes are not copied ahead: past the limits only the LOD shown has copies.
                vertices += mesh.vertexCount;
                if (keptMeshes.Count >= KeptMeshesMost || vertices > KeptVerticesMost)
                {
                    kept.Clear(); keptMeshes.Clear();
                    CopyKeptAhead();
                    return false;
                }
                kept.Add(mesh.SessionId()); keptMeshes.Add(mesh);
            }
            CopyKeptAhead();
            return true;
        }

        void CopyKeptAhead()
        {
            ahead.Clear();
            foreach (var mesh in keptMeshes.Where(mesh => !HasReadable(mesh))) ahead.Enqueue(mesh);
            aheadWork ??= new UiPreviewScheduler.Work(CopyAhead);
            if (ahead.Count > 0) aheadWork.Schedule(); else aheadWork.Cancel();
        }

        /// <summary>Whether a mesh's readable copy is made (or none is needed): tests, and a draw that would rather wait.</summary>
        internal bool HasReadable(Mesh mesh) => !mesh || mesh.isReadable || copies.TryGetValue(mesh.SessionId(), out var copy) && copy;

        // One copy a step: a copy is one Unity call that cannot be split, a mesh of the model at most.
        UiPreviewScheduler.Result CopyAhead(long until)
        {
            while (ahead.Count > 0)
            {
                var mesh = ahead.Dequeue();
                if (!mesh || !kept.Contains(mesh.SessionId()) || HasReadable(mesh)) continue;
                try { Readable(mesh); }
                catch (Exception error) { UvtLog.Warn($"[MeshLab] No readable copy of '{mesh.name}' ahead: {error.Message}"); }
                return ahead.Count > 0 ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
            }
            return UiPreviewScheduler.Result.Done;
        }

        public Mesh Readable(Mesh mesh)
        {
            if (!mesh || mesh.isReadable) return mesh;
            int id = mesh.SessionId();
            if (!copies.TryGetValue(id, out var copy) || !copy) copies[id] = copy = MeshAccess.ReadableCopy(mesh);
            copy.name = mesh.name; copy.hideFlags = HideFlags.HideAndDontSave;
            return copy;
        }

        internal static bool Supports(Mesh mesh, MeshViewport3D.Shading mode)
        {
            if (!mesh) return false;
            if (MeshViewport3D.IsMaterialMode(mode)) return true; // Scalars and neutral defaults also work without UV0.
            switch (mode) {
                case MeshViewport3D.Shading.Shaded: return true;
                case MeshViewport3D.Shading.Positions: return mesh.HasVertexAttribute(VertexAttribute.Position);
                case MeshViewport3D.Shading.VertexColors:
                case MeshViewport3D.Shading.ColorAlpha: return mesh.HasVertexAttribute(VertexAttribute.Color);
                case MeshViewport3D.Shading.Normals: return mesh.HasVertexAttribute(VertexAttribute.Normal);
                case MeshViewport3D.Shading.Tangents:
                case MeshViewport3D.Shading.TangentSign: return mesh.HasVertexAttribute(VertexAttribute.Tangent);
                case MeshViewport3D.Shading.BoneWeights:
                case MeshViewport3D.Shading.BoneIndices:
                    using (var weights = mesh.GetAllBoneWeights()) return weights.Length > 0;
                default:
                    int channel = mode - MeshViewport3D.Shading.UV0;
                    return channel >= 0 && channel < 8 && mesh.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel));
            }
        }

        internal bool SupportsMode(Mesh mesh, MeshViewport3D.Shading mode) => (ModeMask(mesh) & (1 << (int)mode)) != 0;

        /// <summary>The bit of <see cref="ModeMask"/> set when every submesh is triangles or quads: a surface with a UV layout.</summary>
        internal const int OnlyFacesBit = 1 << 30;

        /// <summary>The shading modes a mesh has data for, a bit per mode, and <see cref="OnlyFacesBit"/>: read once
        /// per mesh, so a toolbar asks a level's thousands of meshes one lookup each, not a native call per mode.</summary>
        internal int ModeMask(Mesh mesh)
        {
            if (!mesh) return 0;
            int id = mesh.SessionId();
            if (!supportedModes.TryGetValue(id, out int mask)) {
                for (int i = 0; i < MeshViewport3D.ShadingNames.Length; ++i)
                    if (Supports(mesh, (MeshViewport3D.Shading)i)) mask |= 1 << i;
                if (SubmeshTopology.OnlyFaces(mesh)) mask |= OnlyFacesBit;
                supportedModes[id] = mask;
            }
            return mask;
        }

        internal bool OnlyFaces(Mesh mesh) => (ModeMask(mesh) & OnlyFacesBit) != 0;

        // A model-level summary: only the data the mesh actually carries gets a line,
        // so a plain static mesh never shows skinning or blend-shape noise.
        public string Report(Mesh mesh)
        {
            int id = mesh.SessionId();
            if (reports.TryGetValue(id, out var report)) return report;
            var text = new StringBuilder();
            text.AppendLine($"{UiNumber.Count(mesh.vertexCount)} vertices · {UiNumber.Count(TriangleCount(mesh))} triangles · {mesh.subMeshCount} submesh{(mesh.subMeshCount == 1 ? "" : "es")} · {mesh.indexFormat}");
            text.AppendLine($"Size {mesh.bounds.size:F3} · center {mesh.bounds.center:F3}");
            foreach (var attribute in mesh.GetVertexAttributes())
                text.AppendLine(ChannelLine(mesh, attribute));
            if (mesh.subMeshCount > 1 || !HasOnlyTriangles(mesh))
                for (int sub = 0; sub < mesh.subMeshCount; ++sub)
                    text.AppendLine($"Submesh {sub}: {mesh.GetTopology(sub)} · {UiNumber.Count(mesh.GetIndexCount(sub))} indices · base vertex {mesh.GetBaseVertex(sub)}");
            using (var weights = mesh.GetAllBoneWeights())
                if (weights.Length > 0)
                    text.AppendLine($"Skinning: {UiNumber.Count(weights.Length)} influences · {UiNumber.Count(mesh.bindposes.Length)} bind poses");
            if (mesh.blendShapeCount > 0) {
                text.AppendLine($"Blend shapes: {mesh.blendShapeCount}");
                for (int shape = 0; shape < mesh.blendShapeCount; ++shape)
                    text.AppendLine($"  {mesh.GetBlendShapeName(shape)}: {mesh.GetBlendShapeFrameCount(shape)} frames");
            }
            return reports[id] = text.ToString();
        }

        internal static long TriangleCount(Mesh mesh) => MeshFaces.TriangleCount(mesh);

        static string ChannelLine(Mesh mesh, VertexAttributeDescriptor attribute)
        {
            var text = new StringBuilder($"{ChannelName(attribute.attribute)}: {attribute.format} ×{attribute.dimension}");
            int channel = (int)attribute.attribute - (int)VertexAttribute.TexCoord0;
            if (channel >= 0 && channel <= 7) {
                var uv = new List<Vector4>();
                mesh.GetUVs(channel, uv);
                if (uv.Count > 0) {
                    float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
                    foreach (var value in uv) {
                        minU = Mathf.Min(minU, value.x); maxU = Mathf.Max(maxU, value.x);
                        minV = Mathf.Min(minV, value.y); maxV = Mathf.Max(maxV, value.y);
                    }
                    text.Append($" · U {UiNumber.Of(minU, RangeFormat)}…{UiNumber.Of(maxU, RangeFormat)}");
                    if (attribute.dimension >= 2) text.Append($" · V {UiNumber.Of(minV, RangeFormat)}…{UiNumber.Of(maxV, RangeFormat)}");
                }
            }
            return text.ToString();
        }

        static string ChannelName(VertexAttribute attribute)
        {
            if (attribute >= VertexAttribute.TexCoord0 && attribute <= VertexAttribute.TexCoord7)
                return "UV" + ((int)attribute - (int)VertexAttribute.TexCoord0);
            switch (attribute) {
                case VertexAttribute.Position: return "Position";
                case VertexAttribute.Normal: return "Normal";
                case VertexAttribute.Tangent: return "Tangent";
                case VertexAttribute.Color: return "Color";
                case VertexAttribute.BlendWeight: return "Skin weights";
                case VertexAttribute.BlendIndices: return "Skin indices";
                default: return attribute.ToString();
            }
        }

        internal static Color32[] SkinColors(Mesh mesh, bool indices)
        {
            using (var counts = mesh.GetBonesPerVertex())
            using (var weights = mesh.GetAllBoneWeights()) {
                if (counts.Length != mesh.vertexCount || weights.Length == 0) return null;
                var colors = new Color32[mesh.vertexCount];
                int start = 0;
                for (int v = 0; v < colors.Length; ++v) {
                    float largest = 0; int bone = 0;
                    for (int i = 0; i < counts[v]; ++i) {
                        var weight = weights[start++];
                        if (weight.weight > largest) { largest = weight.weight; bone = weight.boneIndex; }
                    }
                    float brightness = largest > 0 ? 1 : 0;
                    colors[v] = indices ? Color.HSVToRGB(Mathf.Repeat(bone * .618034f, 1), .75f, brightness)
                        : new Color(largest, largest, largest, 1);
                }
                return colors;
            }
        }

        // A mesh as a pick read it, with the tree of its triangles.
        sealed class PickData
        {
            readonly Vector3[] vertices;
            readonly int[] triangles;
            TriangleBvh bvh;

            public PickData(Mesh mesh) { vertices = mesh.vertices; triangles = mesh.triangles; }

            /// <summary>This read with its tree, or the one read before when the mesh holds the same: a mesh may be edited in
            /// place with nothing said of it, so what it holds is compared. Safe on a worker.</summary>
            public PickData Built(PickData known, CancellationToken token)
            {
                if (known != null && Same(known.vertices, vertices) && Same(known.triangles, triangles)) return known;
                bvh = new TriangleBvh(vertices, triangles, token);
                return this;
            }

            public TriangleBvh.RayHit Raycast(Vector3 origin, Vector3 direction) => bvh.Raycast(origin, direction, float.MaxValue);

            static bool Same<T>(T[] previous, T[] current)
            {
                if (previous.Length != current.Length) return false;
                var comparer = EqualityComparer<T>.Default;
                for (int i = 0; i < previous.Length; ++i)
                    if (!comparer.Equals(previous[i], current[i])) return false;
                return true;
            }
        }

        // An item whose box the ray enters, with the ray in the frame of its mesh. The direction is not normalised there, so
        // a distance along it is the one along the ray itself.
        readonly struct PickCrossing
        {
            public readonly int item;
            public readonly Mesh mesh;
            public readonly Vector3 origin, direction;
            public readonly float enter;

            public PickCrossing(int item, Mesh mesh, Vector3 origin, Vector3 direction, float enter)
            {
                this.item = item; this.mesh = mesh; this.origin = origin; this.direction = direction; this.enter = enter;
            }
        }

        // A pick on its way through the items the ray enters, in the order it enters them.
        sealed class PickSearch
        {
            readonly List<PickCrossing> crossings;
            int next;
            float nearest = float.MaxValue;

            public PickSearch(List<PickCrossing> crossings)
            {
                this.crossings = crossings;
                crossings.Sort((a, b) => {
                    int order = a.enter.CompareTo(b.enter);
                    return order != 0 ? order : a.item.CompareTo(b.item);
                });
            }

            /// <summary>The item met first of those looked at, -1 while there is none, and its mesh.</summary>
            public int Found { get; private set; } = -1;
            public Mesh FoundMesh { get; private set; }

            /// <summary>The next mesh to look at; null when no mesh left can be nearer than the one found.</summary>
            public Mesh Next()
            {
                while (next < crossings.Count && !crossings[next].mesh) ++next;
                return next < crossings.Count && crossings[next].enter < nearest ? crossings[next].mesh : null;
            }

            /// <summary>Looks at the next mesh through what was read of it.</summary>
            public void Meet(PickData data)
            {
                var crossing = crossings[next++];
                var hit = data.Raycast(crossing.origin, crossing.direction);
                if (hit.triangleIndex < 0 || hit.t >= nearest) return;
                nearest = hit.t; Found = crossing.item; FoundMesh = crossing.mesh;
            }
        }

        /// <summary>
        /// The item whose surface the ray meets first; false when there is none. A mesh is met only within its bounds, outside
        /// of which Unity does not draw it either. Where a dense mesh stands in the ray's way
        /// and the caller takes the answer <paramref name="later"/>, its tree is built on a worker: false then, and later is
        /// told the item once it is found, unless the items are others by that time. Without later every answer is given in
        /// the call. A new pick takes the place of one that waits.
        /// </summary>
        public bool Pick(IReadOnlyList<MeshViewport3D.Item> items, Vector3 origin, Vector3 direction, out int itemIndex, Action<int> later = null)
        {
            pickWork.Cancel();
            var crossings = new List<PickCrossing>();
            for (int i = 0; i < items.Count; ++i) {
                var mesh = items[i].mesh;
                if (!mesh || items[i].WireOnly) continue;
                var inverse = items[i].matrix.inverse;
                Vector3 from = inverse.MultiplyPoint3x4(origin), along = inverse.MultiplyVector(direction);
                if (Enters(mesh.bounds, from, along, out float enter) && OnlyFaces(mesh))
                    crossings.Add(new PickCrossing(i, mesh, from, along, enter));
            }
            var search = new PickSearch(crossings);
            Action<PickSearch> answer = null;
            if (later != null)
                answer = done => {
                    if (done.Found >= 0 && done.Found < items.Count && items[done.Found].mesh == done.FoundMesh) later(done.Found);
                };
            itemIndex = Finish(search, answer) ? search.Found : -1;
            return itemIndex >= 0;
        }

        // Goes on with a pick: true when it is over, false while it waits for the tree of a dense mesh, its answer given then.
        bool Finish(PickSearch search, Action<PickSearch> answer)
        {
            long left = PickTrianglesAtOnce;
            for (var mesh = search.Next(); mesh; mesh = search.Next()) {
                left -= TriangleCount(mesh);
                if (left < 0 && answer != null) { ReadLater(mesh, search, answer); return false; }
                search.Meet(Remember(mesh, new PickData(mesh).Built(KnownOf(mesh), default)));
            }
            return true;
        }

        void ReadLater(Mesh mesh, PickSearch search, Action<PickSearch> answer)
        {
            pickWork.Enqueue(() => {
                if (!mesh) throw new OperationCanceledException();
                var read = new PickData(mesh); var known = KnownOf(mesh);
                return token => read.Built(known, token);
            }, data => {
                search.Meet(mesh ? Remember(mesh, data) : data);
                if (Finish(search, answer)) answer(search);
            });
        }

        PickData KnownOf(Mesh mesh) => bvhs.TryGetValue(mesh.SessionId(), out var data) ? data : null;
        PickData Remember(Mesh mesh, PickData data) => bvhs[mesh.SessionId()] = data;

        /// <summary>
        /// Whether the ray enters the box, and where, in the measure of its own direction as TriangleBvh.Raycast counts it:
        /// a direction carried into a mesh's frame and not normalised there counts as it did before. The box is taken a
        /// little larger, so that rounding leaves out no triangle lying in one of its sides.
        /// </summary>
        internal static bool Enters(Bounds box, Vector3 origin, Vector3 direction, out float enter)
        {
            enter = 0; float leave = float.MaxValue;
            Vector3 centre = box.center - origin, reach = box.extents;
            float slack = 1e-5f * (box.center.magnitude + reach.magnitude);
            for (int axis = 0; axis < 3; ++axis) {
                float near = centre[axis] - reach[axis] - slack, far = centre[axis] + reach[axis] + slack;
                if (Mathf.Abs(direction[axis]) < 1e-30f) {
                    if (near > 0 || far < 0) return false;
                    continue;
                }
                near /= direction[axis]; far /= direction[axis];
                enter = Mathf.Max(enter, Mathf.Min(near, far)); leave = Mathf.Min(leave, Mathf.Max(near, far));
            }
            return enter <= leave;
        }

        internal static bool HasOnlyTriangles(Mesh mesh)
        {
            for (int sub = 0; sub < mesh.subMeshCount; ++sub)
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) return false;
            return true;
        }

        // One mesh's channels changed: only what was copied and read of it goes (a kept mesh is copied again ahead),
        // so a stroke on one mesh does not copy the whole model again.
        void Invalidate(Mesh mesh)
        {
            if (!mesh) { Clear(); return; }
            int id = mesh.SessionId();
            ForgetReads(id);
            if (copies.TryGetValue(id, out var copy))
            {
                if (copy) { ForgetReads(copy.SessionId()); Object.DestroyImmediate(copy); }
                copies.Remove(id);
            }
            if (kept.Contains(id)) CopyKeptAhead();
        }

        void ForgetReads(int id)
        {
            reports.Remove(id); bvhs.Remove(id); supportedModes.Remove(id);
        }
        public void InvalidateData()
        {
            reports.Clear(); bvhs.Clear(); supportedModes.Clear();
        }

        public void Prune(IReadOnlyList<MeshViewport3D.Item> items)
        {
            var active = new HashSet<int>();
            foreach (var item in items) if (item.mesh) active.Add(item.mesh.SessionId());
            var dropped = new List<int>();
            PruneCopies(active, dropped);
            PruneCache(reports, active, dropped);
            PruneCache(bvhs, active, dropped);
            PruneCache(supportedModes, active, dropped);
        }

        void PruneCopies(HashSet<int> active, List<int> dropped)
        {
            // A kept mesh's copy stays, and its cached reads with it.
            foreach (var pair in copies)
                if (pair.Value && kept.Contains(pair.Key)) { active.Add(pair.Key); active.Add(pair.Value.SessionId()); }
            foreach (var pair in copies)
                if (!pair.Value || !active.Contains(pair.Value.SessionId())) dropped.Add(pair.Key);
            foreach (int id in dropped)
            {
                if (copies[id]) Object.DestroyImmediate(copies[id]);
                copies.Remove(id);
            }
        }

        static void PruneCache<T>(Dictionary<int, T> cache, HashSet<int> active, List<int> dropped)
        {
            dropped.Clear();
            foreach (int id in cache.Keys) if (!active.Contains(id)) dropped.Add(id);
            foreach (int id in dropped) cache.Remove(id);
        }

        public void Clear()
        {
            foreach (var mesh in copies.Values) if (mesh) Object.DestroyImmediate(mesh);
            copies.Clear(); InvalidateData();
            // The kept meshes' copies are made again ahead, from what the meshes hold now.
            if (keptMeshes.Count > 0) CopyKeptAhead();
        }
        public void Dispose()
        {
            VertexChannels.Changed -= Invalidate; VertexChannels.ManyChanged -= invalidateMany;
            aheadWork?.Cancel(); ahead.Clear(); kept.Clear(); keptMeshes.Clear();
            pickWork.Dispose();
            Clear();
        }
    }
}
