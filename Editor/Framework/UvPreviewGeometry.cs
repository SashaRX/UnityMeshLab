using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    // Positions stay in UV space. Panning/zooming changes only DrawMeshNow's matrix;
    // colour/selection changes replace one batch, and topology invalidation clears all.
    internal sealed class UvPreviewGeometry : IDisposable
    {
        /// <summary>A layer of up to this many UV points is built in the repaint that asks for it, a longer one on a worker.</summary>
        internal const int AtOncePoints = 2048;

        /// <summary>When a layer that is not kept is built: within the call, at its turn in the editor's updates, or on a
        /// worker with only its upload in the update.</summary>
        internal enum Turn { Now, Update, Worker }

        // Unity's own hash of a Vector2 gives UVs on a grid (a plane, a terrain) the same value ten times over and more, and
        // each corner of a face looks its vertex up. Equality stays Vector2's and Color's; a float hashes -0 as +0.
        internal sealed class VertexComparer : IEqualityComparer<(Vector2 uv, Color color)>
        {
            internal static readonly VertexComparer Instance = new VertexComparer();
            public bool Equals((Vector2 uv, Color color) a, (Vector2 uv, Color color) b) => a.uv.Equals(b.uv) && a.color.Equals(b.color);
            public int GetHashCode((Vector2 uv, Color color) vertex) => HashCode.Combine(vertex.uv.x, vertex.uv.y,
                vertex.color.r, vertex.color.g, vertex.color.b, vertex.color.a);
        }

        internal sealed class Builder
        {
            readonly CancellationToken token;
            internal Builder(CancellationToken token = default) { this.token = token; }
            readonly List<Vector3> positions = new List<Vector3>();
            readonly List<Color> colors = new List<Color>();
            readonly List<int> indices = new List<int>();
            readonly Dictionary<(Vector2, Color), int> vertices = new Dictionary<(Vector2, Color), int>(VertexComparer.Instance);
            Color color = Color.white;
            internal void SetColor(Color value) => color = value;
            internal void Vertex(Vector2 uv)
            {
                if ((indices.Count & 4095) == 0) token.ThrowIfCancellationRequested();
                var key = (uv, color);
                if (!vertices.TryGetValue(key, out int index)) {
                    index = positions.Count; vertices.Add(key, index);
                    positions.Add(new Vector3(uv.x, 1f - uv.y, 0)); colors.Add(color);
                }
                indices.Add(index);
            }

            internal Mesh Upload(MeshTopology topology)
            {
                var mesh = new Mesh { name = "MeshLab UV batch", hideFlags = HideFlags.HideAndDontSave,
                    indexFormat = IndexFormat.UInt32 };
                try {
                    mesh.SetVertices(positions); mesh.SetColors(colors);
                    mesh.SetIndices(indices, topology, 0);
                    mesh.UploadMeshData(true);
                    return mesh;
                }
                catch { Object.DestroyImmediate(mesh); throw; }
            }
        }

        /// <summary>A mesh laid out by one of its UV channels, with what the material channels' shader reads: the texture
        /// coordinates and the vertex colours. A submesh for each of the mesh's own, its quads as triangles, empty where it
        /// holds lines or points.</summary>
        internal sealed class MaterialFill
        {
            internal Vector3[] positions;
            internal Vector2[] uv;
            internal Color[] colors;
            internal int[][] triangles;

            internal static MaterialFill Build(Vector2[] layout, Vector2[] textureUv, Color[] vertexColors,
                IReadOnlyList<(MeshTopology topology, int[] indices)> parts, CancellationToken token = default)
            {
                int count = layout.Length;
                var fill = new MaterialFill { positions = new Vector3[count], uv = new Vector2[count], colors = new Color[count],
                    triangles = new int[parts.Count][] };
                for (int i = 0; i < count; ++i) {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    fill.positions[i] = new Vector3(layout[i].x, 1f - layout[i].y, 0);
                    if (textureUv != null && i < textureUv.Length) fill.uv[i] = textureUv[i];
                    fill.colors[i] = vertexColors != null && i < vertexColors.Length ? vertexColors[i] : Color.white;
                }
                for (int part = 0; part < parts.Count; ++part) {
                    token.ThrowIfCancellationRequested();
                    fill.triangles[part] = Triangles(parts[part].topology, parts[part].indices, count);
                }
                return fill;
            }

            static int[] Triangles(MeshTopology topology, int[] indices, int count)
            {
                if (topology != MeshTopology.Triangles && topology != MeshTopology.Quads) return Array.Empty<int>();
                int corners = topology == MeshTopology.Quads ? 4 : 3;
                var triangles = new List<int>(topology == MeshTopology.Quads ? indices.Length / 4 * 6 : indices.Length);
                for (int first = 0; first + corners <= indices.Length; first += corners)
                    for (int last = 2; last < corners; ++last) {
                        int a = indices[first], b = indices[first + last - 1], c = indices[first + last];
                        if (Math.Min(a, Math.Min(b, c)) < 0 || Math.Max(a, Math.Max(b, c)) >= count) continue;
                        triangles.Add(a); triangles.Add(b); triangles.Add(c);
                    }
                return triangles.ToArray();
            }

            internal Mesh Upload()
            {
                var mesh = new Mesh { name = "MeshLab UV material fill", hideFlags = HideFlags.HideAndDontSave,
                    indexFormat = IndexFormat.UInt32 };
                try {
                    mesh.SetVertices(positions); mesh.SetUVs(0, uv); mesh.SetColors(colors);
                    mesh.subMeshCount = triangles.Length;
                    for (int part = 0; part < triangles.Length; ++part) mesh.SetIndices(triangles[part], MeshTopology.Triangles, part);
                    mesh.UploadMeshData(true);
                    return mesh;
                }
                catch { Object.DestroyImmediate(mesh); throw; }
            }
        }

        sealed class Entry : IDisposable
        {
            internal object state;
            internal Mesh mesh;
            // The worker prepares the arrays and hands back the upload, which runs on the main thread.
            internal readonly PreviewWork<Func<Mesh>> work = new PreviewWork<Func<Mesh>>("UV draw buffers");
            internal bool disposed;
            // Thousands on a level's UV canvas, let go of together: they go a few a tick.
            public void Dispose() { disposed = true; work.Dispose(); UiDestroyLater.Destroy(mesh); }
        }
        readonly Dictionary<(object uv, object source, string kind), Entry> entries =
            new Dictionary<(object, object, string), Entry>();
        /// <summary>Goes up with every layer built after the call that asked for it.</summary>
        internal int Generation { get; private set; }

        internal Action Ready;
        internal Mesh Get(object uv, object source, string kind, object state, MeshTopology topology, Action<Builder> build, Turn turn = Turn.Now)
        {
            return Keep((uv, source, kind), state, turn, () => token => {
                var builder = new Builder(token);
                build(builder);
                return () => builder.Upload(topology);
            });
        }

        /// <summary>The kept <see cref="MaterialFill"/> of a mesh in a layout, null while it is prepared. The mesh is read
        /// where the arrays are made ready for it: in the editor's update unless it is built now.</summary>
        internal Mesh GetMaterialFill(Vector2[] layout, Mesh source, Vector2[] textureUv, Turn turn)
            => Keep((layout, source, "Material"), textureUv, turn, () => {
                if (!source) throw new OperationCanceledException();
                var colors = source.HasVertexAttribute(VertexAttribute.Color) ? source.colors : null;
                var parts = new (MeshTopology, int[])[source.subMeshCount];
                for (int part = 0; part < parts.Length; ++part) parts[part] = (source.GetTopology(part), source.GetIndices(part));
                return token => MaterialFill.Build(layout, textureUv, colors, parts, token).Upload;
            });

        // The layers waiting for their turn in the editor's updates.
        readonly Queue<(Entry entry, Func<Func<CancellationToken, Func<Mesh>>> prepare)> waiting =
            new Queue<(Entry, Func<Func<CancellationToken, Func<Mesh>>>)>();
        readonly UiPreviewScheduler.Work building;

        internal UvPreviewGeometry() { building = new UiPreviewScheduler.Work(BuildWaiting); }

        UiPreviewScheduler.Result BuildWaiting(long until)
        {
            bool built = false;
            while (waiting.Count > 0 && Stopwatch.GetTimestamp() < until) {
                var (entry, prepare) = waiting.Dequeue();
                if (entry.disposed) continue;
                built = true;
                try { Show(entry, prepare()(CancellationToken.None)()); }
                catch (OperationCanceledException) { /* The mesh is gone since the layer was asked for. */ }
                catch (Exception exception) { UvtLog.Error("UV draw buffers: " + exception.Message); }
            }
            if (built) Ready?.Invoke();
            return waiting.Count > 0 ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }

        /// <summary>Whether a layer waits for its turn in the editor's updates.</summary>
        internal bool Building => building.IsScheduled;

        void Show(Entry entry, Mesh mesh) { entry.mesh = mesh; ++Generation; }

        Mesh Keep((object uv, object source, string kind) key, object state, Turn turn, Func<Func<CancellationToken, Func<Mesh>>> prepare)
        {
            if (entries.TryGetValue(key, out var entry) && Equals(entry.state, state)) return entry.mesh;
            entry?.Dispose();
            entry = new Entry { state = state }; entries[key] = entry;
            if (turn == Turn.Now) entry.mesh = prepare()(CancellationToken.None)();
            else if (turn == Turn.Worker) entry.work.Enqueue(prepare, upload => { Show(entry, upload()); Ready?.Invoke(); });
            else {
                waiting.Enqueue((entry, prepare));
                if (!building.IsScheduled) building.Schedule();
            }
            return entry.mesh;
        }

        internal void InvalidateUv(object uv)
        {
            var stale = entries.Keys.Where(key => ReferenceEquals(key.uv, uv)).ToArray();
            foreach (var key in stale) { entries[key].Dispose(); entries.Remove(key); }
        }

        internal static Matrix4x4 Matrix(float x, float y, float size) =>
            Matrix4x4.TRS(new Vector3(x, y, 0), Quaternion.identity, new Vector3(size, size, 1));

        public void Dispose()
        {
            building.Cancel(); waiting.Clear();
            foreach (var entry in entries.Values) entry.Dispose();
            entries.Clear();
        }
    }
}
