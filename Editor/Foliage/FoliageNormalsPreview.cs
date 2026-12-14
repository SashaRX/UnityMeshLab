using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Read-only source context and face paint, independent of a completed capture.</summary>
    internal sealed class FoliageNormalsPreview : IDisposable
    {
        internal static readonly Color32 ProxySourceColor = new Color32(60, 220, 95, 255);
        internal static readonly Color32 TransferOnlyColor = new Color32(245, 180, 45, 255);
        internal static readonly Color32 ExcludedColor = new Color32(80, 85, 95, 255);
        internal sealed class Source
        {
            internal MeshRenderer renderer;
            internal Mesh mesh, mask;
            internal Matrix4x4 matrix;
            internal Material[] materials;
            internal int lod;
            internal Vector3[] normalLines = Array.Empty<Vector3>();
        }
        sealed class Input
        {
            internal Vector3[] positions;
            internal Vector3[] normals;
            internal Matrix4x4 matrix;
            internal int[][] indices;
            internal MeshTopology[] topology;
            internal bool[] selected;
            internal bool proxySource;
        }
        sealed class Paint
        {
            internal Vector3[] positions;
            internal Color32[] colors;
            internal Vector3[] normalLines;
        }
        readonly List<Source> sources = new List<Source>();
        readonly List<Mesh> owned = new List<Mesh>();
        readonly PreviewWork<List<Paint>> work = new PreviewWork<List<Paint>>("[Foliage] Selection preview");
        internal int[] Levels { get; private set; } = Array.Empty<int>();
        internal string Error { get; private set; }
        internal bool IsPending => building != null || work.IsPending;
        internal Action Repaint;
        /// <summary>The preview's own copies are being announced as gone: none is a mesh the tab reads.</summary>
        internal bool Clearing { get; private set; }

        /// <summary>The share of an editor tick the read of the renderers and the making of the masks take.</summary>
        internal const double StepSeconds = 0.008;

        // A read in flight: the renderers' meshes copied a few ms an editor tick, the paint on the worker after it,
        // the masks made a few a tick; the sources are shown together once all is done, never a part of the model.
        // A level's thousands of renderers read in one tick held the editor for seconds.
        sealed class Build
        {
            internal readonly List<Source> sources = new List<Source>();
            internal readonly List<Input> inputs = new List<Input>();
            internal readonly List<Mesh> copies = new List<Mesh>();
            // The meshes read (never their copies): a change of one while the read goes on starts it again.
            internal readonly HashSet<Mesh> read = new HashSet<Mesh>();
            internal List<Paint> paints;
            internal bool painted;
            internal IEnumerator<bool> steps;
        }
        Build building;
        bool ticking;

        internal IEnumerable<Source> Sources(int lod)
        {
            if (Levels.Length > 0 && Array.IndexOf(Levels, lod) < 0) lod = Levels[0];
            return sources.Where(s => s.renderer && (s.lod < 0 || s.lod == lod));
        }

        internal void Refresh(GameObject root, FoliageNormalsSettings settings, FoliageNormalsPipeline pipeline)
        {
            StopBuild();
            ClearMeshes();
            Error = null;
            var options = settings.Snapshot();
            var next = new Build();
            next.steps = Steps(next, root, options, pipeline);
            building = next;
            Tick(true);
        }

        internal bool ContainsSource(Mesh mesh) => sources.Any(source =>
            source.renderer && FoliageLodSelection.SharedMesh(source.renderer) == mesh) ||
            building != null && !ReferenceEquals(mesh, null) && building.read.Contains(mesh);

        /// <summary>Adds the meshes the shown sources are read from to <paramref name="meshes"/>.</summary>
        internal void AddSources(HashSet<Mesh> meshes)
        {
            foreach (var source in sources)
            {
                var mesh = source.renderer ? FoliageLodSelection.SharedMesh(source.renderer) : null;
                if (mesh) meshes.Add(mesh);
            }
            if (building != null) meshes.UnionWith(building.read);
        }

        void Tick(bool on)
        {
            if (on == ticking) return;
            ticking = on;
            Hook(Advance, on);
        }

        static void Hook(EditorApplication.CallbackFunction advance, bool on)
        {
            EditorApplication.update -= advance;
            if (on) EditorApplication.update += advance;
        }

        void Advance()
        {
            var build = building;
            if (build == null) { Tick(false); return; }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool more;
            try
            {
                do more = build.steps.MoveNext();
                while (more && build.steps.Current && building == build && watch.Elapsed.TotalSeconds < StepSeconds);
            }
            catch (Exception exception)
            {
                if (building != build) return;
                UvtLog.Error("[Foliage] Selection preview: " + exception.Message);
                StopBuild();
                Repaint?.Invoke();
                return;
            }
            if (building != build || more) return;
            building = null;
            Tick(false);
            owned.AddRange(build.copies);
            sources.AddRange(build.sources);
            Levels = sources.Select(s => s.lod).Where(lod => lod >= 0).Distinct().OrderBy(lod => lod).ToArray();
            Repaint?.Invoke();
        }

        // A step returns true to go on in the same tick, false to wait for the next.
        IEnumerator<bool> Steps(Build build, GameObject root, FoliageNormalsSettings options, FoliageNormalsPipeline pipeline)
        {
            if (!root) yield break;
            // A transferred/applied mesh never replaces the captured "before" view.
            var originals = new Dictionary<MeshRenderer, Mesh>();
            foreach (var target in pipeline.Targets)
                if (target.renderer && !originals.ContainsKey(target.renderer)) originals.Add(target.renderer, target.original);
            Mesh MeshFor(MeshRenderer renderer) => (originals.TryGetValue(renderer, out var original) ? original : null)
                ?? FoliageLodSelection.SharedMesh(renderer);
            var plan = new List<FoliageLodSelection.Target>();
            using (var resolving = FoliageLodSelection.ResolveSteps(root, options, CancellationToken.None, MeshFor, plan).GetEnumerator())
            {
                while (true)
                {
                    bool more;
                    try { more = resolving.MoveNext(); }
                    catch (InvalidOperationException e) { Error = e.Message; plan.Clear(); more = false; }
                    if (!more) break;
                    yield return true;
                }
            }
            var targets = new Dictionary<MeshRenderer, FoliageLodSelection.Target>();
            foreach (var target in plan)
                if (target.renderer && !targets.ContainsKey(target.renderer)) targets.Add(target.renderer, target);
            var renderers = root.GetComponentsInChildren<MeshRenderer>().Concat(plan.Select(t => t.renderer)).Distinct().ToList();
            yield return true;
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var mesh = MeshFor(renderer);
                if (!mesh) continue;
                build.read.Add(mesh);
                var readable = MeshAccess.Readable(mesh, out bool copy, preserveVertexLayout: true);
                if (!copy)
                {
                    readable = UnityEngine.Object.Instantiate(readable);
                    readable.hideFlags = HideFlags.HideAndDontSave;
                }
                readable.name = mesh.name;
                build.copies.Add(readable);
                targets.TryGetValue(renderer, out var target);
                var matrix = PreviewSpace.LocalToRelatedRoot(renderer.transform, root.transform);
                build.sources.Add(new Source { renderer = renderer, mesh = readable, materials = renderer.sharedMaterials,
                    matrix = matrix,
                    lod = FoliageLodSelection.Level(renderer, mesh) });
                build.inputs.Add(Snapshot(readable, target, matrix));
                yield return true;
            }
            var inputs = build.inputs;
            work.Enqueue(() => token => inputs.Select(input => BuildPaint(input, token)).ToList(), paints =>
            {
                build.paints = paints;
                build.painted = true;
            });
            while (!build.painted && work.IsPending) yield return false;
            // A paint that failed (said in the log) leaves the sources without their masks.
            var made = build.paints ?? new List<Paint>();
            for (int i = 0; i < made.Count && i < build.sources.Count; i++)
            {
                var mask = Mask(made[i]);
                build.copies.Add(mask);
                build.sources[i].mask = mask;
                build.sources[i].normalLines = made[i].normalLines;
                yield return true;
            }
        }

        // A read given up: its copies were never shown.
        void StopBuild()
        {
            var build = building;
            building = null;
            Tick(false);
            if (build == null) return;
            foreach (var mesh in build.copies) UiDestroyLater.Destroy(mesh);
            build.copies.Clear();
        }

        static Input Snapshot(Mesh mesh, FoliageLodSelection.Target target, Matrix4x4 matrix)
        {
            var input = new Input { positions = mesh.vertices, indices = new int[mesh.subMeshCount][],
                normals = mesh.normals, matrix = matrix,
                topology = new MeshTopology[mesh.subMeshCount], selected = target?.submeshes, proxySource = target?.proxySource ?? false };
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                input.indices[sub] = mesh.GetIndices(sub);
                input.topology[sub] = mesh.GetTopology(sub);
            }
            return input;
        }

        static Paint BuildPaint(Input input, CancellationToken token)
        {
            var positions = new List<Vector3>();
            var colors = new List<Color32>();
            var selectedVertices = new bool[input.positions.Length];
            for (int sub = 0; sub < input.indices.Length; sub++)
            {
                token.ThrowIfCancellationRequested();
                if (input.topology[sub] != MeshTopology.Triangles) continue;
                AppendFaceCorners(input, sub, positions, colors, selectedVertices, token);
            }
            return new Paint { positions = positions.ToArray(), colors = colors.ToArray(), normalLines = SourceNormalLines(input, selectedVertices, token) };
        }

        static void AppendFaceCorners(Input input, int sub, List<Vector3> positions, List<Color32> colors,
            bool[] selectedVertices, CancellationToken token)
        {
            bool selected = input.selected != null && input.selected[sub];
            var color = ExcludedColor;
            if (selected) color = input.proxySource ? ProxySourceColor : TransferOnlyColor;
            // Separate face corners keep shared selected/excluded vertices distinct.
            foreach (int index in input.indices[sub])
            {
                if ((positions.Count & 4095) == 0) token.ThrowIfCancellationRequested();
                positions.Add(input.positions[index]);
                colors.Add(color);
                if (selected) selectedVertices[index] = true;
            }
        }

        static Vector3[] SourceNormalLines(Input input, bool[] selected, CancellationToken token)
        {
            if (input.normals.Length != input.positions.Length) return Array.Empty<Vector3>();
            var lines = new List<Vector3>();
            var normalMatrix = input.matrix.inverse.transpose;
            var vertices = new List<int>();
            for (int i = 0; i < selected.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (selected[i]) vertices.Add(i);
            }
            int stride = Math.Max(1, (vertices.Count + 255) / 256);
            for (int v = 0; v < vertices.Count; v += stride)
            {
                token.ThrowIfCancellationRequested();
                int i = vertices[v];
                var direction = MeshGeometry.UnitDirection(normalMatrix.MultiplyVector(input.normals[i]));
                if (!MeshGeometry.UsableNormal(direction)) continue;
                var point = input.matrix.MultiplyPoint3x4(input.positions[i]);
                lines.Add(point); lines.Add(point + direction);
            }
            return lines.ToArray();
        }

        internal Bounds Bounds(int lod)
        {
            var bounds = new Bounds(); bool any = false;
            foreach (var source in Sources(lod))
            {
                var next = MeshGeometry.TransformBounds(source.mesh.bounds, source.matrix);
                if (any) bounds.Encapsulate(next); else { bounds = next; any = true; }
            }
            return bounds;
        }

        internal static void AppendSourceNormalLines(Source source, float length, List<Vector3> lines)
        {
            for (int i = 0; i < source.normalLines.Length; i += 2)
            {
                var point = source.normalLines[i];
                lines.Add(point); lines.Add(point + (source.normalLines[i + 1] - point) * length);
            }
        }

        static Mesh Mask(Paint paint)
        {
            var mesh = new Mesh { name = "Foliage selection mask", hideFlags = HideFlags.HideAndDontSave,
                indexFormat = paint.positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            try
            {
                mesh.vertices = paint.positions;
                mesh.colors32 = paint.colors;
                mesh.triangles = Enumerable.Range(0, paint.positions.Length).ToArray();
                mesh.RecalculateBounds();
                return mesh;
            }
            catch { UnityEngine.Object.DestroyImmediate(mesh); throw; }
        }

        void ClearMeshes()
        {
            // Announced together, destroyed a few a tick: a level's 31,824 copies announced one by one held a
            // selection change for minutes, destroyed at once the tab's leaving 570 ms.
            Clearing = true;
            try { VertexChannels.RaiseChanged(owned); }
            finally { Clearing = false; }
            foreach (var mesh in owned) if (mesh) UiDestroyLater.Destroy(mesh);
            owned.Clear(); sources.Clear(); Levels = Array.Empty<int>();
        }

        public void Dispose()
        {
            StopBuild();
            work.Dispose();
            ClearMeshes();
        }

        internal static void AppendNormalLines(FoliageTargetSnapshot target, bool after, Vector3 offset, float length, List<Vector3> lines)
        {
            var normals = after && target.working ? target.working.normals : target.localNormals;
            int stride = Math.Max(1, (target.selectedVertices.Count(selected => selected) + 255) / 256);
            int nextDuplicate = target.localPositions.Length, selectedOrdinal = 0;
            for (int i = 0; i < target.positions.Length; i++)
            {
                if (!target.selectedVertices[i]) continue;
                int v = target.excludedVertices[i] && target.working ? nextDuplicate++ : i;
                if (selectedOrdinal++ % stride != 0) continue;
                var start = target.positions[i] + offset;
                var direction = after && target.working ? MeshGeometry.UnitDirection(target.normalLocalToCapture.MultiplyVector(normals[v]))
                    : target.captureNormals[i];
                lines.Add(start); lines.Add(start + direction * length);
            }
        }
    }
}
