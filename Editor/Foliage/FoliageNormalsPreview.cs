using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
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
        internal bool IsPending => building != null || work.IsPending || retired.Count > 0;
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
            /// <summary>What the scene had of the plant when the read began, and why no leaves could be told apart in it.</summary>
            internal Hash128 state;
            internal string error;
            /// <summary>Asked by an event that may have nothing to do with the plant: with the state of the sources shown it ends there.</summary>
            internal bool onlyIfChanged, unchanged;
        }
        Build building;
        // The state and the plant of the sources shown; no state while there are none.
        Hash128? shownState;
        GameObject shownRoot;
        // The meshes of the sources shown before, destroyed in the ticks after their replacement.
        readonly List<Mesh> retired = new List<Mesh>();
        UiPreviewScheduler.Work previewTicks;

        internal IEnumerable<Source> Sources(int lod)
        {
            if (Levels.Length > 0 && Array.IndexOf(Levels, lod) < 0) lod = Levels[0];
            return sources.Where(s => s.renderer && (s.lod < 0 || s.lod == lod));
        }

        /// <summary>
        /// Reads the plant again in the ticks after this one. The sources shown stand until the new ones are whole; those of
        /// another plant go at once. <paramref name="onlyIfChanged"/>: only when its objects, meshes, materials or places are
        /// others than those shown (a mesh edited in place is not seen: its own event reads the plant without this).
        /// </summary>
        internal void Refresh(GameObject root, FoliageNormalsSettings settings, FoliageNormalsPipeline pipeline, bool onlyIfChanged = false)
        {
            // A full read in flight was asked for something this event does not know of.
            bool maySkip = onlyIfChanged && shownState.HasValue && (building == null || building.onlyIfChanged);
            StopBuild();
            if (!root || root != shownRoot)
            {
                ClearMeshes();
                Error = null;
            }
            shownRoot = root;
            var options = settings.Snapshot();
            var next = new Build { onlyIfChanged = maySkip };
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
            while (retired.Count > 0 && System.Diagnostics.Stopwatch.GetTimestamp() < until)
            {
                var old = retired[retired.Count - 1];
                retired.RemoveAt(retired.Count - 1);
                if (old) UnityEngine.Object.DestroyImmediate(old);
            }
            if (retired.Count > 0) return UiPreviewScheduler.Result.Continue;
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
                // What is shown is of a plant that is no longer so, and nothing takes its place.
                ClearMeshes();
                Error = null;
                Repaint?.Invoke();
                return UiPreviewScheduler.Result.Done;
            }
            if (building != build) return UiPreviewScheduler.Result.Continue;
            if (more) return build.steps.Current ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Wait;
            build.steps.Dispose();
            building = null;
            Error = build.error;
            if (!build.unchanged) Show(build);
            Repaint?.Invoke();
            return retired.Count > 0 ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }

        void Show(Build build)
        {
            Retire();
            owned.AddRange(build.copies);
            sources.AddRange(build.sources);
            Levels = sources.Select(s => s.lod).Where(lod => lod >= 0).Distinct().OrderBy(lod => lod).ToArray();
            shownState = build.state;
        }

        // A step returns true to go on in the same tick, false to wait for the next.
        IEnumerator<bool> Steps(Build build, GameObject root, FoliageNormalsSettings options, FoliageNormalsPipeline pipeline)
        {
            if (!root) yield break;
            // A transferred/applied mesh never replaces the captured "before" view.
            var originals = new Dictionary<MeshRenderer, Mesh>();
            foreach (var target in pipeline.Targets)
                if (target.renderer && !originals.ContainsKey(target.renderer)) originals.Add(target.renderer, target.original);
            var contents = new FoliageTargetSnapshot.MeshContents();
            Mesh MeshFor(MeshRenderer renderer) => (originals.TryGetValue(renderer, out var original) ? original : null)
                ?? FoliageLodSelection.ModelMesh(renderer, contents);
            var plan = new List<FoliageLodSelection.Target>();
            using (var resolving = FoliageLodSelection.ResolveSteps(root, options, CancellationToken.None, MeshFor, plan).GetEnumerator())
            {
                while (true)
                {
                    bool more;
                    try { more = resolving.MoveNext(); }
                    catch (InvalidOperationException e) { build.error = e.Message; plan.Clear(); more = false; }
                    if (!more) break;
                    yield return true;
                }
            }
            var targets = new Dictionary<MeshRenderer, FoliageLodSelection.Target>();
            foreach (var target in plan)
                if (target.renderer && !targets.ContainsKey(target.renderer)) targets.Add(target.renderer, target);
            var renderers = root.GetComponentsInChildren<MeshRenderer>().Concat(plan.Select(t => t.renderer)).Distinct().ToList();
            yield return true;
            // One read of where each stands, for the state and for what is shown: the editor goes on between the two.
            var matrices = new Dictionary<MeshRenderer, Matrix4x4>();
            var state = new Hash128();
            state.Append(build.error ?? "");
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                targets.TryGetValue(renderer, out var target);
                var matrix = PreviewSpace.LocalToRelatedRoot(renderer.transform, root.transform);
                matrices.Add(renderer, matrix);
                AppendState(ref state, renderer, MeshFor(renderer), target, matrix);
                yield return true;
            }
            build.state = state;
            if (build.onlyIfChanged && state == shownState)
            {
                build.unchanged = true;
                yield break;
            }
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || !matrices.TryGetValue(renderer, out var matrix)) continue;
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
                build.sources.Add(new Source { renderer = renderer, mesh = geometry.mesh, materials = FoliageLodSelection.Materials(renderer),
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

        // All that the sources are made of, but for the contents of the meshes.
        static void AppendState(ref Hash128 state, MeshRenderer renderer, Mesh mesh, FoliageLodSelection.Target target, Matrix4x4 matrix)
        {
            var shown = FoliageLodSelection.SharedMesh(renderer);
            state.Append(renderer.SessionId());
            state.Append(shown ? shown.SessionId() : 0);
            state.Append(mesh ? mesh.SessionId() : 0);
            state.Append(FoliageLodSelection.Level(renderer, mesh));
            state.Append(ref matrix);
            foreach (var material in FoliageLodSelection.Materials(renderer)) state.Append(material ? material.SessionId() : 0);
            if (target == null) return;
            state.Append(target.proxySource ? 1 : 2);
            foreach (bool selected in target.submeshes) state.Append(selected ? 1 : 0);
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
                normals = mesh.normals };
            for (int sub = 0; sub < mesh.subMeshCount; sub++) input.indices[sub] = MeshFaces.Triangles(mesh, sub);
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
            Retire();
            foreach (var mesh in retired) if (mesh) UiDestroyLater.Destroy(mesh);
            retired.Clear();
            shownState = null;
        }

        // The sources shown are out of use, their meshes still to be destroyed.
        void Retire()
        {
            // Announced together, destroyed a few a tick: a level's 31,824 copies announced one by one held a
            // selection change for minutes, destroyed at once the tab's leaving 570 ms.
            Clearing = true;
            try { VertexChannels.RaiseChanged(owned); }
            finally { Clearing = false; }
            retired.AddRange(owned);
            owned.Clear(); sources.Clear(); Levels = Array.Empty<int>();
        }

        public void Dispose()
        {
            StopBuild();
            work.Dispose();
            ClearMeshes();
        }

        /// <summary>
        /// A target's direction arrows, picked once: at most 256 of its selected vertices, and the result's directions there.
        /// Drawing them copied every normal of the result and went over all its vertices at each repaint.
        /// </summary>
        internal sealed class Arrows
        {
            readonly int[] vertices;
            // Where the result has the normal of each: a vertex of a boundary takes it from its copy.
            readonly int[] resultVertices;
            Mesh result;
            Vector3[] resultDirections;

            internal Arrows(FoliageTargetSnapshot target)
            {
                int count = 0;
                foreach (bool selected in target.selectedVertices) if (selected) count++;
                int stride = Math.Max(1, (count + 255) / 256);
                vertices = new int[(count + stride - 1) / stride];
                resultVertices = new int[vertices.Length];
                int nextDuplicate = target.localPositions.Length, ordinal = 0, next = 0;
                for (int i = 0; i < target.selectedVertices.Length; i++)
                {
                    if (!target.selectedVertices[i]) continue;
                    int v = target.excludedVertices[i] ? nextDuplicate++ : i;
                    if (ordinal++ % stride != 0) continue;
                    vertices[next] = i;
                    resultVertices[next++] = v;
                }
            }

            internal void Append(FoliageTargetSnapshot target, bool after, Vector3 offset, float length, List<Vector3> lines)
            {
                bool ofResult = after && target.working;
                if (ofResult && result != target.working) ReadResult(target);
                for (int k = 0; k < vertices.Length; k++)
                {
                    int i = vertices[k];
                    var start = target.positions[i] + offset;
                    lines.Add(start); lines.Add(start + (ofResult ? resultDirections[k] : target.captureNormals[i]) * length);
                }
            }

            void ReadResult(FoliageTargetSnapshot target)
            {
                var normals = target.working.normals;
                resultDirections = Array.ConvertAll(resultVertices, v => MeshGeometry.UnitDirection(target.normalLocalToCapture.MultiplyVector(normals[v])));
                result = target.working;
            }
        }

        internal static void AppendNormalLines(FoliageTargetSnapshot target, bool after, Vector3 offset, float length, List<Vector3> lines)
        {
            // Its vertices are still being read on a worker.
            if (!target.Prepared) return;
            target.arrows ??= new Arrows(target);
            target.arrows.Append(target, after, offset, length, lines);
        }
    }
}
