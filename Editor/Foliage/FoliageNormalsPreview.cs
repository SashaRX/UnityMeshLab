using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
        // Repeated prefab instances read the same geometry. Keep one immutable source copy and snapshot
        // per mesh for this build; renderer placement and face selection remain independent.
        sealed class Geometry
        {
            internal Mesh mesh;
            internal Vector3[] positions;
            internal Vector3[] normals;
            internal int[][] indices;
            internal MeshTopology[] topology;
        }
        sealed class Input
        {
            internal Geometry geometry;
            internal Matrix4x4 matrix;
            internal bool[] selected;
            internal bool proxySource;
        }
        sealed class MaskData
        {
            internal Vector3[] positions;
            internal Color32[] colors;
            internal int[] normalVertices;
            internal Mesh mesh; // assigned only on the main thread when this mask is uploaded
        }
        sealed class Paint
        {
            internal MaskData mask;
            internal Vector3[] normalLines;
        }
        readonly struct MaskKey : IEquatable<MaskKey>
        {
            readonly Geometry geometry;
            readonly bool[] selected;
            readonly bool proxySource;
            internal MaskKey(Input input) { geometry = input.geometry; selected = input.selected; proxySource = input.proxySource; }
            public bool Equals(MaskKey other)
            {
                if (!ReferenceEquals(geometry, other.geometry) || proxySource != other.proxySource) return false;
                if (ReferenceEquals(selected, other.selected)) return true;
                if (selected == null || other.selected == null || selected.Length != other.selected.Length) return false;
                for (int i = 0; i < selected.Length; i++) if (selected[i] != other.selected[i]) return false;
                return true;
            }
            public override bool Equals(object obj) => obj is MaskKey other && Equals(other);
            public override int GetHashCode()
            {
                unchecked {
                    int hash = geometry.GetHashCode() * 397 ^ (proxySource ? 1 : 0);
                    if (selected != null) foreach (bool value in selected) hash = hash * 31 + (value ? 1 : 0);
                    return hash;
                }
            }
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

        // A read in flight: the renderers' meshes copied a few ms an editor tick, the paint on the worker after it,
        // the masks made a few a tick; the sources are shown together once all is done, never a part of the model.
        // A level's thousands of renderers read in one tick held the editor for seconds.
        sealed class Build
        {
            internal readonly List<Source> sources = new List<Source>();
            internal readonly List<Input> inputs = new List<Input>();
            internal readonly List<Mesh> copies = new List<Mesh>();
            internal readonly Dictionary<Mesh, Geometry> geometry = new Dictionary<Mesh, Geometry>();
            // The meshes read (never their copies): a change of one while the read goes on starts it again.
            internal readonly HashSet<Mesh> read = new HashSet<Mesh>();
            internal List<Paint> paints;
            internal bool painted;
            internal IEnumerator<bool> steps;
        }
        Build building;
        UiPreviewScheduler.Work previewTicks;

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
            previewTicks ??= new UiPreviewScheduler.Work(Advance);
            previewTicks.Schedule();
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

        UiPreviewScheduler.Result Advance(long until)
        {
            var build = building;
            if (build == null) return UiPreviewScheduler.Result.Done;
            bool more;
            try
            {
                do more = build.steps.MoveNext();
                while (more && build.steps.Current && building == build && System.Diagnostics.Stopwatch.GetTimestamp() < until);
            }
            catch (Exception exception)
            {
                if (building != build) return UiPreviewScheduler.Result.Continue;
                UvtLog.Error("[Foliage] Selection preview: " + exception.Message);
                StopBuild();
                Repaint?.Invoke();
                return UiPreviewScheduler.Result.Done;
            }
            if (building != build) return UiPreviewScheduler.Result.Continue;
            if (more) return build.steps.Current ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Wait;
            build.steps.Dispose();
            building = null;
            owned.AddRange(build.copies);
            sources.AddRange(build.sources);
            Levels = sources.Select(s => s.lod).Where(lod => lod >= 0).Distinct().OrderBy(lod => lod).ToArray();
            Repaint?.Invoke();
            return UiPreviewScheduler.Result.Done;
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
                ?? FoliageLodSelection.ModelMesh(renderer);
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
                build.read.Add(FoliageLodSelection.SharedMesh(renderer));
                if (!build.geometry.TryGetValue(mesh, out var geometry))
                {
                    var readable = MeshAccess.Readable(mesh, out bool copy, preserveVertexLayout: true);
                    if (!copy)
                    {
                        readable = UnityEngine.Object.Instantiate(readable);
                        readable.hideFlags = HideFlags.HideAndDontSave;
                    }
                    readable.name = mesh.name;
                    build.copies.Add(readable);
                    geometry = Snapshot(readable);
                    build.geometry.Add(mesh, geometry);
                }
                targets.TryGetValue(renderer, out var target);
                var matrix = PreviewSpace.LocalToRelatedRoot(renderer.transform, root.transform);
                build.sources.Add(new Source { renderer = renderer, mesh = geometry.mesh, materials = renderer.sharedMaterials,
                    matrix = matrix,
                    lod = FoliageLodSelection.Level(renderer, mesh) });
                build.inputs.Add(new Input { geometry = geometry, matrix = matrix,
                    selected = target?.submeshes, proxySource = target?.proxySource ?? false });
                yield return true;
            }
            build.geometry.Clear();
            work.Enqueue(() => {
                // The worker owns this array. Cancellation can release the builder's list without racing it.
                var inputs = build.inputs.ToArray();
                build.inputs.Clear();
                return token => BuildPaints(inputs, token);
            }, paints =>
            {
                build.paints = paints;
                build.painted = true;
            });
            while (!build.painted && work.IsPending) yield return false;
            // A paint that failed (said in the log) leaves the sources without their masks.
            var made = build.paints ?? new List<Paint>();
            for (int i = 0; i < made.Count && i < build.sources.Count; i++)
            {
                var paint = made[i];
                if (!paint.mask.mesh)
                {
                    paint.mask.mesh = Mask(paint.mask);
                    build.copies.Add(paint.mask.mesh);
                }
                build.sources[i].mask = paint.mask.mesh;
                build.sources[i].normalLines = made[i].normalLines;
                made[i] = null;
                yield return true;
            }
            build.paints = null;
        }

        // A read given up: its copies were never shown.
        void StopBuild()
        {
            var build = building;
            building = null;
            previewTicks?.Cancel();
            work.Cancel();
            if (build == null) return;
            build.steps.Dispose();
            foreach (var mesh in build.copies) UiDestroyLater.Destroy(mesh);
            build.copies.Clear();
            build.inputs.Clear(); build.geometry.Clear(); build.paints = null;
        }

        static Geometry Snapshot(Mesh mesh)
        {
            var input = new Geometry { mesh = mesh, positions = mesh.vertices, indices = new int[mesh.subMeshCount][],
                normals = mesh.normals, topology = new MeshTopology[mesh.subMeshCount] };
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                input.indices[sub] = mesh.GetIndices(sub);
                input.topology[sub] = mesh.GetTopology(sub);
            }
            return input;
        }

        static List<Paint> BuildPaints(Input[] inputs, CancellationToken token)
        {
            var masks = new Dictionary<MaskKey, MaskData>();
            var paints = new List<Paint>(inputs.Length);
            foreach (var input in inputs)
            {
                token.ThrowIfCancellationRequested();
                var key = new MaskKey(input);
                if (!masks.TryGetValue(key, out var mask))
                {
                    mask = BuildMask(input, token);
                    masks.Add(key, mask);
                }
                paints.Add(new Paint { mask = mask, normalLines = SourceNormalLines(input, mask.normalVertices, token) });
            }
            return paints;
        }

        static MaskData BuildMask(Input input, CancellationToken token)
        {
            var positions = new List<Vector3>();
            var colors = new List<Color32>();
            var selectedVertices = new bool[input.geometry.positions.Length];
            for (int sub = 0; sub < input.geometry.indices.Length; sub++)
            {
                token.ThrowIfCancellationRequested();
                if (input.geometry.topology[sub] != MeshTopology.Triangles) continue;
                AppendFaceCorners(input, sub, positions, colors, selectedVertices, token);
            }
            return new MaskData { positions = positions.ToArray(), colors = colors.ToArray(),
                normalVertices = SampleNormalVertices(selectedVertices, token) };
        }

        static void AppendFaceCorners(Input input, int sub, List<Vector3> positions, List<Color32> colors,
            bool[] selectedVertices, CancellationToken token)
        {
            bool selected = input.selected != null && input.selected[sub];
            var color = ExcludedColor;
            if (selected) color = input.proxySource ? ProxySourceColor : TransferOnlyColor;
            // Separate face corners keep shared selected/excluded vertices distinct.
            foreach (int index in input.geometry.indices[sub])
            {
                if ((positions.Count & 4095) == 0) token.ThrowIfCancellationRequested();
                positions.Add(input.geometry.positions[index]);
                colors.Add(color);
                if (selected) selectedVertices[index] = true;
            }
        }

        static int[] SampleNormalVertices(bool[] selected, CancellationToken token)
        {
            int count = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (selected[i]) ++count;
            }
            if (count == 0) return Array.Empty<int>();
            int stride = Math.Max(1, (count + 255) / 256);
            var vertices = new int[(count + stride - 1) / stride];
            int ordinal = 0, next = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (selected[i] && ordinal++ % stride == 0) vertices[next++] = i;
            }
            return vertices;
        }

        static Vector3[] SourceNormalLines(Input input, int[] vertices, CancellationToken token)
        {
            if (input.geometry.normals.Length != input.geometry.positions.Length || vertices.Length == 0) return Array.Empty<Vector3>();
            var lines = new Vector3[vertices.Length * 2];
            var normalMatrix = input.matrix.inverse.transpose;
            int count = 0;
            foreach (int i in vertices)
            {
                token.ThrowIfCancellationRequested();
                var direction = MeshGeometry.UnitDirection(normalMatrix.MultiplyVector(input.geometry.normals[i]));
                if (!MeshGeometry.UsableNormal(direction)) continue;
                var point = input.matrix.MultiplyPoint3x4(input.geometry.positions[i]);
                lines[count++] = point; lines[count++] = point + direction;
            }
            if (count != lines.Length) Array.Resize(ref lines, count);
            return lines;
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

        static Mesh Mask(MaskData paint)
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
