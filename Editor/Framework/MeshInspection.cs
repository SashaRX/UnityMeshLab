using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    // Shared, read-only inspection of the actual displayed mesh. UVs are optional.
    internal sealed class MeshInspection : IDisposable
    {
        const string RangeFormat = "0.###";
        readonly Dictionary<int, Mesh> copies = new Dictionary<int, Mesh>();
        readonly Dictionary<int, string> reports = new Dictionary<int, string>();
        readonly Dictionary<int, int> supportedModes = new Dictionary<int, int>();
        sealed class PickData
        {
            public Vector3[] vertices;
            public int[] triangles;
            public TriangleBvh bvh;
        }
        readonly Dictionary<int, PickData> bvhs = new Dictionary<int, PickData>();
        readonly List<Vector3> pickPositions = new List<Vector3>();
        readonly List<int> pickTriangles = new List<int>();
        readonly List<int> pickSubmeshTriangles = new List<int>();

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
                if (!mesh || mesh.isReadable || kept.Contains(mesh.GetInstanceID())) continue;
                // A level's thousands of meshes are not copied ahead: past the limits only the LOD shown has copies.
                vertices += mesh.vertexCount;
                if (keptMeshes.Count >= KeptMeshesMost || vertices > KeptVerticesMost)
                {
                    kept.Clear(); keptMeshes.Clear();
                    CopyKeptAhead();
                    return false;
                }
                kept.Add(mesh.GetInstanceID()); keptMeshes.Add(mesh);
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
        internal bool HasReadable(Mesh mesh) => !mesh || mesh.isReadable || copies.TryGetValue(mesh.GetInstanceID(), out var copy) && copy;

        // One copy a step: a copy is one Unity call that cannot be split, a mesh of the model at most.
        UiPreviewScheduler.Result CopyAhead(long until)
        {
            while (ahead.Count > 0)
            {
                var mesh = ahead.Dequeue();
                if (!mesh || !kept.Contains(mesh.GetInstanceID()) || HasReadable(mesh)) continue;
                try { Readable(mesh); }
                catch (Exception error) { UvtLog.Warn($"[MeshLab] No readable copy of '{mesh.name}' ahead: {error.Message}"); }
                return ahead.Count > 0 ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
            }
            return UiPreviewScheduler.Result.Done;
        }

        public Mesh Readable(Mesh mesh)
        {
            if (!mesh || mesh.isReadable) return mesh;
            int id = mesh.GetInstanceID();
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
            int id = mesh.GetInstanceID();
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
            int id = mesh.GetInstanceID();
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

        internal static long TriangleCount(Mesh mesh)
        {
            long triangles = 0;
            for (int sub = 0; sub < mesh.subMeshCount; ++sub)
            {
                var topology = mesh.GetTopology(sub);
                if (topology == MeshTopology.Triangles) triangles += (long)mesh.GetIndexCount(sub) / 3;
                else if (topology == MeshTopology.Quads) triangles += (long)mesh.GetIndexCount(sub) / 4 * 2;
            }
            return triangles;
        }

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

        public bool Pick(IReadOnlyList<MeshViewport3D.Item> items, Vector3 origin, Vector3 direction, out int itemIndex)
        {
            itemIndex = -1; float nearest = float.MaxValue;
            for (int i = 0; i < items.Count; ++i) {
                var mesh = items[i].mesh;
                if (!mesh || items[i].WireOnly || !SubmeshTopology.OnlyFaces(mesh)) continue;
                int id = mesh.GetInstanceID();
                ReadPickGeometry(mesh);
                if (!bvhs.TryGetValue(id, out var data) || !SameValues(data.vertices, pickPositions) || !SameValues(data.triangles, pickTriangles))
                    bvhs[id] = data = BuildPickData();
                var inverse = items[i].matrix.inverse;
                var hit = data.bvh.Raycast(inverse.MultiplyPoint3x4(origin), inverse.MultiplyVector(direction), float.MaxValue);
                // Keep the local direction unnormalised: t remains the world ray parameter.
                if (hit.triangleIndex < 0 || hit.t >= nearest) continue;
                nearest = hit.t; itemIndex = i;
            }
            return itemIndex >= 0;
        }

        void ReadPickGeometry(Mesh mesh)
        {
            mesh.GetVertices(pickPositions);
            pickTriangles.Clear();
            for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                mesh.GetTriangles(pickSubmeshTriangles, sub);
                pickTriangles.AddRange(pickSubmeshTriangles);
            }
        }

        PickData BuildPickData()
        {
            var vertices = pickPositions.ToArray();
            var triangles = pickTriangles.ToArray();
            return new PickData { vertices = vertices, triangles = triangles, bvh = new TriangleBvh(vertices, triangles) };
        }

        static bool SameValues<T>(T[] previous, List<T> current)
        {
            if (previous.Length != current.Count) return false;
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < previous.Length; ++i)
                if (!comparer.Equals(previous[i], current[i])) return false;
            return true;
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
            int id = mesh.GetInstanceID();
            ForgetReads(id);
            if (copies.TryGetValue(id, out var copy))
            {
                if (copy) { ForgetReads(copy.GetInstanceID()); Object.DestroyImmediate(copy); }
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
            foreach (var item in items) if (item.mesh) active.Add(item.mesh.GetInstanceID());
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
                if (pair.Value && kept.Contains(pair.Key)) { active.Add(pair.Key); active.Add(pair.Value.GetInstanceID()); }
            foreach (var pair in copies)
                if (!pair.Value || !active.Contains(pair.Value.GetInstanceID())) dropped.Add(pair.Key);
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
            Clear();
        }
    }
}
